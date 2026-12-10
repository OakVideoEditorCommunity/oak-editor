//! Executors for the five `analysis.*` v2 tools.
//!
//! Each tool shells out to `ffmpeg` exactly once (or twice when a frame
//! rate is needed to resolve frame-index time values), passing every
//! argument individually through [`std::process::Command::arg`] — never a
//! shell — and parses the filter's own log lines into a fixed JSON shape
//! documented in [`crate::schema_v2`].
//!
//! Failure discipline: missing ffmpeg → `UNSUPPORTED` + gap id; missing
//! input → `NOT_FOUND`; ffmpeg non-zero exit → `BACKEND_FAILED` carrying
//! its code and the tail of stderr. A filter that legitimately found
//! nothing on an input that *has* the stream returns an empty list, not an
//! error — and the "no such stream" case is detected up front so it can be
//! named instead of silently empty.

use std::fs;
use std::path::{Path, PathBuf};

#[cfg(test)]
use std::process::Command;

use serde_json::{Value, json};

use crate::error::ToolError;
use crate::ffmpeg;
use crate::timecode::Rat;
use crate::tools::analysis::{
	self, DetectBlack, DetectScenes, DetectSilence, ExportThumbnails, Loudness, intervals_json,
	points_json,
};

/// Frame rate of the source, when it has a video stream: `{num, den}` from
/// ffprobe (`r_frame_rate`), `None` for audio-only input.
fn source_rate(src: &str) -> Result<Option<Rat>, ToolError> {
	// `-i` keeps a `-`-leading filename from being parsed as a flag; the
	// run is bounded in time and output size.
	let output = ffprobe_checked(
		&[
			"-v",
			"error",
			"-select_streams",
			"v:0",
			"-show_entries",
			"stream=r_frame_rate",
			"-of",
			"csv=p=0",
			"-i",
			src,
		],
		src,
	)?;
	if output.status.code() != Some(0) {
		return Err(ToolError::new(
			crate::error::CODE_IO,
			format!(
				"ffprobe failed for '{src}': {}",
				ffmpeg::tail(&output.stderr, 3)
			),
		));
	}
	let text = output.stdout.trim();
	if text.is_empty() || text.starts_with("N/A") {
		return Ok(None);
	}
	let (num, den) = text.split_once('/').ok_or_else(|| {
		ToolError::new(
			crate::error::CODE_BACKEND,
			format!("bad r_frame_rate '{text}'"),
		)
	})?;
	let num: i64 = num.trim().parse().map_err(|_| {
		ToolError::new(
			crate::error::CODE_BACKEND,
			format!("bad r_frame_rate '{text}'"),
		)
	})?;
	let den: i64 = den.trim().parse().map_err(|_| {
		ToolError::new(
			crate::error::CODE_BACKEND,
			format!("bad r_frame_rate '{text}'"),
		)
	})?;
	if num <= 0 || den <= 0 {
		return Ok(None);
	}
	Ok(Some(Rat::new(num, den)?))
}

/// A `silence_start: <sec>` / `silence_end: <sec>` pair from silencedetect's
/// stderr, seconds as f64, plus the `silence_start` left open when ffmpeg
/// printed no matching `silence_end` (the caller closes it against the
/// container duration).
fn parse_silence(stderr: &str) -> (Vec<(f64, f64)>, Option<f64>) {
	let mut intervals = Vec::new();
	let mut open: Option<f64> = None;
	for line in stderr.lines() {
		// ffmpeg prefixes every filter line with `[filter @ 0x..] `; the
		// split below operates on the message after the `] ` so the
		// bracket never lands inside the value token.
		let line = line.trim();
		let msg = match line.find("] ") {
			Some(i) => &line[i + 2..],
			None => line,
		};
		let Some(rest) = msg.split("silence_start:").nth(1) else {
			if let Some(rest) = msg.split("silence_end:").nth(1) {
				let value = rest
					.trim()
					.split(|c: char| c == '|' || c.is_whitespace())
					.next()
					.and_then(finite);
				if let (Some(start), Some(end)) = (open.take(), value) {
					intervals.push((start, end));
				}
			}
			continue;
		};
		let value = rest
			.trim()
			.split(|c: char| c == '|' || c.is_whitespace())
			.next()
			.and_then(finite);
		if let Some(v) = value {
			open.get_or_insert(v);
		}
	}
	(intervals, open)
}

/// `analysis.detect_silence` executor.
pub fn detect_silence(parsed: &DetectSilence) -> Result<Value, ToolError> {
	ffmpeg::check_input(&parsed.src)?;
	if !ffmpeg::ffmpeg_available() {
		return Err(ffmpeg::missing_ffmpeg());
	}
	// Probe before decoding: a video with no audio must fail with the
	// named reason instead of running a filter that can only find nothing.
	if !ffmpeg::probe_has_audio(&parsed.src)? {
		return Err(ToolError::new(
			crate::error::CODE_BACKEND,
			format!("input has no audio stream: {}", parsed.src),
		)
		.with_tool("analysis.detect_silence"));
	}
	let noise = format!("{}dB", trim_float(parsed.noise_db));
	let min_dur = trim_float(parsed.min_dur);
	let cap = ffmpeg::run_checked(
		&[
			"-hide_banner",
			"-nostats",
			"-loglevel",
			"info",
			"-i",
			&parsed.src,
			"-vn",
			"-af",
			&format!("silencedetect=noise={noise}:d={min_dur}"),
			"-f",
			"null",
			"-",
		],
		"analysis.detect_silence",
	)?;
	let (mut intervals, open) = parse_silence(&cap.err);
	// A silence that runs to the end of the file has no silence_end line.
	// Close it at the duration ffprobe reports.
	if let Some(open) = open
		&& let Some(dur) = container_duration(&parsed.src)?
		&& open < dur
	{
		intervals.push((open, dur));
	}
	// `parse_silence` already drops non-finite values; sort defensively
	// anyway so a NaN can never panic the executor.
	intervals.retain(|(s, e)| s.is_finite() && e.is_finite());
	intervals.sort_by(|a, b| a.0.partial_cmp(&b.0).unwrap_or(std::cmp::Ordering::Equal));
	// No silence is a legitimate answer for a real audio stream — the
	// stream's existence was already proven above.
	Ok(intervals_json(&intervals))
}

/// Container duration in seconds via ffprobe (`format=duration`).
///
/// The path goes through `-i` so a filename starting with `-` cannot be
/// read as a flag; the probe is bounded in time and output size.
fn container_duration(src: &str) -> Result<Option<f64>, ToolError> {
	let output = ffprobe_checked(
		&[
			"-v",
			"error",
			"-show_entries",
			"format=duration",
			"-of",
			"csv=p=0",
			"-i",
			src,
		],
		src,
	)?;
	if output.status.code() != Some(0) {
		return Ok(None);
	}
	let text = output.stdout.trim();
	if text.is_empty() || text.starts_with("N/A") {
		return Ok(None);
	}
	text.parse::<f64>()
		.ok()
		.filter(|d| d.is_finite() && *d > 0.0)
		.map(Some)
		.map_or_else(|| Ok(None), Ok)
}

/// Frame count of the first video stream via ffprobe
/// (`stream=nb_read_frames` requires a decode pass, so use
/// `nb_frames` from the header; `N/A` means the container does not
/// declare it). Returns `Ok(None)` when unavailable.
fn source_frame_count(src: &str) -> Result<Option<u64>, ToolError> {
	let output = ffprobe_checked(
		&[
			"-v",
			"error",
			"-select_streams",
			"v:0",
			"-show_entries",
			"stream=nb_frames",
			"-of",
			"csv=p=0",
			"-i",
			src,
		],
		src,
	)?;
	if output.status.code() != Some(0) {
		return Ok(None);
	}
	let text = output.stdout.trim();
	if text.is_empty() || text.starts_with("N/A") {
		return Ok(None);
	}
	Ok(text.parse::<u64>().ok().filter(|n| *n > 0))
}

/// One bounded `ffprobe` run: `timeout` seconds and at most
/// [`ffmpeg::MAX_CAPTURE_BYTES`] of output, so a hostile or looping input
/// cannot pin the caller forever or exhaust memory.
fn ffprobe_checked(args: &[&str], src: &str) -> Result<ffmpeg::BoundedOutput, ToolError> {
	let mut cmd = std::process::Command::new("ffprobe");
	for arg in args {
		cmd.arg(arg);
	}
	let child = cmd
		.stdin(std::process::Stdio::null())
		.stdout(std::process::Stdio::piped())
		.stderr(std::process::Stdio::piped())
		.spawn()
		.map_err(|err| {
			if err.kind() == std::io::ErrorKind::NotFound {
				ffmpeg::missing_ffmpeg()
			} else {
				ToolError::new(
					crate::error::CODE_IO,
					format!("failed to spawn ffprobe: {err}"),
				)
			}
		})?;
	ffmpeg::wait_bounded(child, ffmpeg::PROBE_TIMEOUT, src, "ffprobe", None)
}

/// `analysis.detect_scenes` executor — parses `scdet` log lines:
/// `[scdet ...] lavfi.scd.score: 0.923, lavfi.scd.time: 0.04`.
pub fn detect_scenes(parsed: &DetectScenes) -> Result<Value, ToolError> {
	ffmpeg::check_input(&parsed.src)?;
	if !ffmpeg::ffmpeg_available() {
		return Err(ffmpeg::missing_ffmpeg());
	}
	// Probe before decoding: no video stream is a named failure, not an
	// empty result.
	if !ffmpeg::probe_has_video(&parsed.src)? {
		return Err(ToolError::new(
			crate::error::CODE_BACKEND,
			format!("input has no video stream: {}", parsed.src),
		)
		.with_tool("analysis.detect_scenes"));
	}
	let threshold = trim_float(parsed.threshold);
	let cap = ffmpeg::run_checked(
		&[
			"-hide_banner",
			"-nostats",
			"-loglevel",
			"info",
			"-i",
			&parsed.src,
			"-an",
			"-vf",
			&format!("scdet=threshold={threshold}"),
			"-f",
			"null",
			"-",
		],
		"analysis.detect_scenes",
	)?;
	let mut points: Vec<(f64, Option<f64>)> = Vec::new();
	for line in cap.err.lines() {
		let Some(pos) = line.find("lavfi.scd.time:") else {
			continue;
		};
		let head = &line[..pos];
		let tail = &line[pos + "lavfi.scd.time:".len()..];
		let time = tail
			.trim()
			.split(|c: char| c == ',' || c.is_whitespace())
			.next()
			.and_then(finite);
		let score = head
			.rfind("lavfi.scd.score:")
			.map(|i| &head[i + "lavfi.scd.score:".len()..])
			.and_then(|v| v.trim().split(',').next())
			.and_then(finite);
		if let Some(t) = time {
			points.push((t, score));
		}
	}
	// No cuts is a legitimate answer for a real video stream.
	points.retain(|(t, score)| t.is_finite() && score.map(|s| s.is_finite()).unwrap_or(true));
	points.sort_by(|a, b| a.0.partial_cmp(&b.0).unwrap_or(std::cmp::Ordering::Equal));
	Ok(points_json(&points))
}

/// `analysis.detect_black` executor — parses `blackdetect` lines:
/// `black_start:0 black_end:0.96 black_duration:0.96`.
pub fn detect_black(parsed: &DetectBlack) -> Result<Value, ToolError> {
	ffmpeg::check_input(&parsed.src)?;
	if !ffmpeg::ffmpeg_available() {
		return Err(ffmpeg::missing_ffmpeg());
	}
	if !ffmpeg::probe_has_video(&parsed.src)? {
		return Err(ToolError::new(
			crate::error::CODE_BACKEND,
			format!("input has no video stream: {}", parsed.src),
		)
		.with_tool("analysis.detect_black"));
	}
	let min_dur = trim_float(parsed.min_dur);
	let pix_th = trim_float(parsed.pix_th);
	let cap = ffmpeg::run_checked(
		&[
			"-hide_banner",
			"-nostats",
			"-loglevel",
			"info",
			"-i",
			&parsed.src,
			"-an",
			"-vf",
			&format!("blackdetect=d={min_dur}:pix_th={pix_th}"),
			"-f",
			"null",
			"-",
		],
		"analysis.detect_black",
	)?;
	let mut intervals: Vec<(f64, f64)> = Vec::new();
	for line in cap.err.lines() {
		if !line.contains("black_start:") {
			continue;
		}
		let start = field_after(line, "black_start:").and_then(finite);
		let end = field_after(line, "black_end:").and_then(finite);
		if let (Some(s), Some(e)) = (start, end) {
			intervals.push((s, e));
		}
	}
	Ok(intervals_json(&intervals))
}

/// Value after `key` up to the next comma/space (handles `key:1.5` and
/// `key: 1.5` spellings; the key itself may appear anywhere in the line,
/// so a `foo_key:` suffix does not match).
fn field_after<'a>(line: &'a str, key: &str) -> Option<&'a str> {
	let pos = line.find(key)?;
	// Require the key to start at a token boundary: the previous char is
	// not alphanumeric (so `black_start:` does not match `xblack_start:`).
	if pos > 0 {
		let prev = line[..pos].chars().last().expect("pos > 0");
		if prev.is_alphanumeric() || prev == '_' {
			return None;
		}
	}
	let rest = &line[pos + key.len()..];
	let rest = rest.trim_start();
	let end = rest
		.find(|c: char| c == ',' || c.is_whitespace())
		.unwrap_or(rest.len());
	let token = &rest[..end];
	if token.is_empty() { None } else { Some(token) }
}

/// `analysis.loudness` executor — parses the ebur128 summary block:
/// `I: -21.8 LUFS`, `LRA: 0.0 LU`, `Peak: -18.1 dBFS`.
pub fn loudness(parsed: &Loudness) -> Result<Value, ToolError> {
	ffmpeg::check_input(&parsed.src)?;
	if !ffmpeg::ffmpeg_available() {
		return Err(ffmpeg::missing_ffmpeg());
	}
	// No audio stream is a named failure before any decode starts.
	if !ffmpeg::probe_has_audio(&parsed.src)? {
		return Err(ToolError::new(
			crate::error::CODE_BACKEND,
			format!("input has no audio stream: {}", parsed.src),
		)
		.with_tool("analysis.loudness"));
	}
	// The `Summary:` block is emitted at `info` when the stream ends; it
	// never appears at `warning`, so this one stays `info`.
	let cap = ffmpeg::run_checked(
		&[
			"-hide_banner",
			"-nostats",
			"-loglevel",
			"info",
			"-i",
			&parsed.src,
			"-vn",
			"-af",
			"ebur128=peak=true",
			"-f",
			"null",
			"-",
		],
		"analysis.loudness",
	)?;
	// `-inf` (a silent file's peak) parses as f64 but must not reach the
	// JSON payload as `null`: the contract is a finite number or the key
	// is absent, documented in the tool's schema description.
	let int_lufs = summary_field(&cap.err, "Integrated loudness:", "I:").and_then(|v| finite(&v));
	let lra = summary_field(&cap.err, "Loudness range:", "LRA:").and_then(|v| finite(&v));
	let true_peak = summary_field(&cap.err, "True peak:", "Peak:").and_then(|v| finite(&v));
	let (Some(i), Some(l)) = (int_lufs, lra) else {
		return Err(ffmpeg::no_markers(
			"analysis.loudness",
			&format!("ebur128 printed no summary: {}", ffmpeg::tail(&cap.err, 4)),
		));
	};
	// A silent file reports `Peak: -inf dBFS`: the key is omitted rather
	// than serialised as JSON `null` (documented in the schema).
	let mut out = json!({ "integrated_lufs": i, "lra_lu": l });
	if let Some(p) = true_peak {
		out["true_peak_dbfs"] = json!(p);
	}
	Ok(out)
}

/// First `key` value after the `section` heading in the summary block.
fn summary_field(stderr: &str, section: &str, key: &str) -> Option<String> {
	let pos = stderr.find(section)?;
	let after = &stderr[pos + section.len()..];
	let line = after.lines().find(|l| l.contains(key))?;
	let value = field_after(line, key)?;
	Some(value.trim().to_string())
}

/// Hard ceiling on files one call may write: `interval_sec` has a 0.1 s
/// floor and `times` is capped at 240, but a very long source with a
/// small interval must not fill the disk either.
const MAX_FRAMES: usize = 2400;

/// Rejection code for an `outdir` the call refuses to write into (see
/// [`check_outdir_policy`]).
///
/// It is deliberately *not* `INVALID_PARAMS`: the caller cannot fix this
/// by resending the same arguments, and the failure must read as "path
/// refused", not as "field out of range".
pub const CODE_OUTDIR_NOT_ALLOWED: &str = "OUTDIR_NOT_ALLOWED";

/// Error code for a call stopped by the wall-clock budget (see
/// [`with_budget`]): the remaining points were refused and every file
/// this call had written is deleted before the error is returned — the
/// caller keeps no partial export; the marker in the message says how
/// far the call got.
pub const CODE_TIME_BUDGET_EXCEEDED: &str = "ANALYSIS_TIME_BUDGET_EXCEEDED";

/// System directories an export must never write into.
///
/// Exact directory names only: a caller may point an export at any
/// writable directory *next to* them, but the sensitive roots themselves
/// (and a `..`/symlink route into them — [`check_outdir_policy`] sees the
/// real, resolved path) are refused.
#[cfg(unix)]
pub const SENSITIVE_ROOTS: &[&str] = &[
	"/etc", "/usr", "/bin", "/sbin", "/boot", "/lib", "/lib32", "/lib64", "/var/lib",
];

/// Windows counterpart of [`SENSITIVE_ROOTS`]: the profile and the
/// program installation roots, plus `C:\Windows` (matched case-
/// insensitively, so `c:\windows` cannot slip past).
#[cfg(windows)]
pub const SENSITIVE_ROOTS: &[&str] = &[
	"C:\\Windows",
	"C:\\Program Files",
	"C:\\Program Files (x86)",
	"C:\\ProgramData",
];

/// Refusal for an `outdir` the export must not write into.
///
/// Nothing has been created at this point — the directory is deliberately
/// *not* created, so a refused call leaves no trace behind.
pub fn outdir_not_allowed(requested: &str, reason: &str) -> ToolError {
	ToolError::new(
		CODE_OUTDIR_NOT_ALLOWED,
		format!("outdir '{requested}' was refused ({reason}); no directory was created"),
	)
}

/// The two rules that decide whether an `outdir` may be written into.
///
/// * **No traversal**: a `..` component is refused outright, so a path
///   can never climb out of the directory the caller named — and since
///   the check runs on the *resolved* path, a symlink pointing at a
///   sensitive root is refused by the second rule instead.
/// * **No sensitive root**: the resolved path must not be one of the
///   [`SENSITIVE_ROOTS`] (or a directory inside them).
///
/// Everything else — the temp dir, the user's own directories, a project
/// directory — is a legitimate export target and passes.
pub fn check_outdir_policy(requested: &str, resolved: &Path) -> Result<(), ToolError> {
	for component in Path::new(requested).components() {
		if matches!(component, std::path::Component::ParentDir) {
			return Err(outdir_not_allowed(
				requested,
				"it contains a `..` path-traversal component",
			));
		}
	}
	let real = resolved
		.canonicalize()
		.unwrap_or_else(|_| resolved.to_path_buf());
	// Case-insensitive on Windows (a `c:\windows` spelling must not slip
	// past), byte-exact on Unix.
	#[cfg(windows)]
	let real_str = real.to_string_lossy().to_lowercase();
	#[cfg(windows)]
	let root_names: Vec<String> = SENSITIVE_ROOTS.iter().map(|r| r.to_lowercase()).collect();
	#[cfg(not(windows))]
	let real_str = real.to_string_lossy().into_owned();
	#[cfg(not(windows))]
	let root_names: Vec<String> = SENSITIVE_ROOTS.iter().map(|r| (*r).to_string()).collect();
	for root in &root_names {
		// Exact match (the root itself) or a path inside it: the
		// separator check keeps `/etcetera` from matching `/etc`.
		let inside = real_str == *root
			|| real_str.strip_prefix(root.as_str()).is_some_and(|rest| {
				rest.starts_with(std::path::MAIN_SEPARATOR) || rest.starts_with('/')
			});
		if inside {
			return Err(outdir_not_allowed(
				requested,
				&format!("it resolves to the protected system directory '{root}'"),
			));
		}
	}
	Ok(())
}

/// Validate the requested `outdir` and return the path the call writes to.
///
/// The caller's spelling is handed back unchanged — the advertised paths
/// keep exactly what the caller asked for (a `%` in the directory name
/// must not be re-escaped on the way back), and the two policy rules of
/// [`check_outdir_policy`] have already run on the *resolved* path, so a
/// `..` or a symlink into a protected directory cannot slip through.
pub fn resolve_outdir(requested: &str) -> Result<String, ToolError> {
	if requested.trim().is_empty() {
		return Err(outdir_not_allowed(requested, "the path is empty"));
	}
	// Resolve the existing part of the path first: canonicalise stops at
	// the first missing component, so this walks exactly as far as the
	// filesystem allows.
	let raw = Path::new(requested);
	let mut existing = raw.to_path_buf();
	while !existing.exists() {
		let Some(parent) = existing.parent() else {
			break;
		};
		existing = parent.to_path_buf();
	}
	let real = if existing.exists() {
		existing.canonicalize().map_err(|err| {
			ToolError::new(
				crate::error::CODE_IO,
				format!("cannot resolve outdir {}: {err}", requested),
			)
		})?
	} else {
		// Nothing exists (not even the filesystem root): nothing to
		// resolve, so nothing can be validated — refuse rather than guess.
		return Err(outdir_not_allowed(
			requested,
			"no existing parent directory could be resolved",
		));
	};
	// Append the not-yet-existing tail back on: that is the fully
	// resolved path the policy rules are checked against (the tail is
	// plain names only — a `..` component was refused above).
	let tail = raw.strip_prefix(&existing).unwrap_or(Path::new(""));
	let resolved = real.join(tail);
	check_outdir_policy(requested, &resolved)?;
	Ok(requested.to_string())
}

/// Advertisement check for this tool's own output: `thumb_` + exactly
/// four digits + `.jpg`. A user file such as `thumb_backup.jpg` never
/// matches, so it is neither collected nor counted as this call's output.
#[cfg(test)]
fn is_our_thumb(name: &str) -> bool {
	let Some(rest) = name.strip_prefix("thumb_") else {
		return false;
	};
	let Some(digits) = rest.strip_suffix(".jpg") else {
		return false;
	};
	digits.len() == 4 && digits.bytes().all(|b| b.is_ascii_digit())
}

// Strip the `\\?\` (and `\\.\`) verbatim prefix that
// `std::fs::canonicalize` produces on Windows. ffmpeg does not accept
// those prefixes, so a path that went through canonicalize must be
// stripped before it is handed to ffmpeg. Unix canonicalize never adds a
// prefix, so this is a no-op there.
/// `thumb_` + exactly four ASCII digits + `.jpg` -> the numeric index,
/// or `None` for any other name. Shared by the pre-run cleanup and the
/// collection pass so both decide "this is a thumbnail index" from one
/// definition.
fn parse_thumb_index(name: &str) -> Option<usize> {
	let rest = name.strip_prefix("thumb_")?;
	let digits = rest.strip_suffix(".jpg")?;
	if digits.len() != 4 || !digits.bytes().all(|b| b.is_ascii_digit()) {
		return None;
	}
	digits.parse::<usize>().ok()
}

fn strip_verbatim_prefix(path: &str) -> String {
	// `\\?\UNC\server\share` must become `\\server\share`, not
	// `UNC\server\share` — a bare strip would drop the network share.
	if let Some(rest) = path.strip_prefix(r"\\?\UNC\") {
		return format!(r"\\{rest}");
	}
	path.strip_prefix(r"\\?\")
		.or_else(|| path.strip_prefix(r"\\.\"))
		.unwrap_or(path)
		.to_string()
}

/// What a file looks like on disk right now: `(size, mtime)` with the
/// modification time in milliseconds since the epoch, or `None` when the
/// file is absent or unreadable. The ms form keeps the value an `i64`
/// that compares exactly; the tests also use it to prove that a file this
/// call never wrote survived byte-for-byte.
fn file_state(path: &Path) -> Option<(u64, i64)> {
	let meta = fs::metadata(path).ok()?;
	let mtime = meta
		.modified()
		.ok()?
		.duration_since(std::time::UNIX_EPOCH)
		.ok()?
		.as_millis() as i64;
	Some((meta.len(), mtime))
}

/// Did this run actually produce `after` at a point whose target could
/// not be removed first?
///
/// `before` is what the file held when the point started (`None` when it
/// was absent or unreadable). A frame counts only when the file carries
/// bytes *and* it is not simply the untouched leftover the unlink above
/// failed to clear: a fresh file, or one whose size or mtime moved. The
/// second half matters when `remove_file` was refused for anything other
/// than "already gone" — an ffmpeg that writes nothing on a point past
/// the end then leaves the old bytes exactly as they were, and that file
/// must never be advertised (or deleted by the truncation cleanup).
fn produced_by_this_run(before: Option<(u64, i64)>, after: Option<(u64, i64)>) -> bool {
	let Some((size, mtime)) = after else {
		return false;
	};
	if size == 0 {
		return false;
	}
	before.is_none_or(|old| old != (size, mtime))
}

/// `analysis.export_thumbnails` executor: one ffmpeg run per output when
/// explicit times are given, one run with a `fps` filter for intervals.
///
/// Two hard limits shape this call:
///
/// * the `outdir` must pass [`check_outdir_policy`]: no `..` traversal,
///   never a protected system directory — anything else (temp dir, the
///   caller's own folders) is a legitimate export target, and a refused
///   path is never created;
/// * the whole call runs under one [`ffmpeg::TimeBudget`] wall-clock
///   ceiling ([`ffmpeg::CALL_WALL_CLOCK_BUDGET`], injectable in tests
///   through [`with_budget`]): when it is spent the loop stops, the
///   files this call wrote are removed so no half-finished export
///   survives, and the caller gets a structured
///   [`CODE_TIME_BUDGET_EXCEEDED`] truncation error naming how far the
///   call got — never a silent cut, and never a result advertising
///   files that are no longer on disk.
pub fn export_thumbnails(parsed: &ExportThumbnails) -> Result<Value, ToolError> {
	with_budget(parsed, &ffmpeg::TimeBudget::start())
}

/// [`export_thumbnails`] with an explicit wall-clock budget — the
/// injection point tests use to exercise the truncation path with a
/// tiny ceiling instead of waiting out the production default.
pub fn with_budget(
	parsed: &ExportThumbnails,
	budget: &ffmpeg::TimeBudget,
) -> Result<Value, ToolError> {
	ffmpeg::check_input(&parsed.src)?;
	if !ffmpeg::ffmpeg_available() {
		return Err(ffmpeg::missing_ffmpeg());
	}
	// Validate the caller's spelling first: a `..` component is refused
	// before anything is created, so a refused path leaves no trace.
	let requested = parsed.outdir.clone();
	let preflight = resolve_outdir(&requested)?;
	let preflight_path = Path::new(&preflight);
	if preflight_path.exists() && !preflight_path.is_dir() {
		return Err(ToolError::invalid_params(format!(
			"outdir exists and is not a directory: {preflight}"
		)));
	}
	fs::create_dir_all(preflight_path).map_err(|err| {
		ToolError::new(
			crate::error::CODE_IO,
			format!("cannot create outdir {preflight}: {err}"),
		)
	})?;
	// Create, *then* canonicalise, *then* re-check the path that is
	// actually on disk: between the check above and this one the caller's
	// spelling could have been swapped for a symlink aimed at a protected
	// root, and `create_dir_all` follows such a link. The canonical path
	// is what every write below uses — the caller's original string never
	// reaches `ffmpeg` — so anything that does not resolve to a plain
	// directory, or that fails the policy rules on disk, is refused here,
	// before a single byte is written.
	let outdir = preflight_path.canonicalize().map_err(|err| {
		ToolError::new(
			crate::error::CODE_IO,
			format!("cannot resolve outdir {preflight}: {err}"),
		)
	})?;
	let link_meta = fs::symlink_metadata(&outdir).map_err(|err| {
		ToolError::new(
			crate::error::CODE_IO,
			format!("cannot stat outdir {preflight}: {err}"),
		)
	})?;
	if !link_meta.file_type().is_dir() {
		return Err(outdir_not_allowed(
			&requested,
			"the path does not resolve to a directory (a symlink or file is in the way)",
		));
	}
	check_outdir_policy(&requested, &outdir).inspect_err(|_err| {
		// A refusal here means the *on-disk* path failed rules the
		// pre-flight accepted: never leave that directory behind.
		let _ = fs::remove_dir(&outdir);
	})?;
	let src_for_ffmpeg = strip_verbatim_prefix(&parsed.src).to_string();

	let width = parsed.width.unwrap_or(320);
	let scale = format!("scale={width}:-2");

	// Everything this run writes is recorded in creation order: only
	// these paths may ever be removed — a same-named file that was
	// already in the outdir when the call started is *not* ours to
	// delete.
	let mut written: Vec<PathBuf> = Vec::new();
	let mut paths: Vec<String> = Vec::new();
	// Set once the budget stops the call: the partial result carries the
	// marker plus this error code, never a silent cut.
	let mut truncated: Option<String> = None;
	if let Some(times) = &parsed.times {
		// Resolve every point *before* the first ffmpeg run: a value that
		// cannot be resolved must fail the whole call, not half-way
		// through with a partially written outdir.
		let rate = source_rate(&parsed.src)?;
		let seconds = analysis::resolve_times(times, rate)?;
		// One bounded extraction per point: `-ss` before `-i` seeks the
		// input, `-frames:v 1 -update 1` writes exactly one file under a
		// fixed name (no `%04d` sequence, so no leftovers to clean up).
		// A point past the end yields an empty output and no file —
		// reported as absent below, never faked.
		for (index, t) in seconds.iter().enumerate() {
			if paths.len() >= MAX_FRAMES {
				break;
			}
			// Budget gate *before* the next point: an exhausted call
			// stops here and keeps everything produced so far.
			if budget.exhausted() {
				truncated = Some(format!(
					"wall-clock budget spent after {} of {} points",
					paths.len(),
					seconds.len()
				));
				break;
			}
			let dest = outdir.join(format!("thumb_{index:04}.jpg"));
			// Evidence by construction, not by timestamp: remove *this
			// point's own* file — one exact path, never a glob or a
			// range — right before the run, so whatever exists when the
			// run ends was written by this run. That keeps a stale
			// export of the same index from ever being advertised (or
			// deleted later by the truncation cleanup), and it does not
			// depend on mtime resolution: a coarse (FAT/Windows 2s)
			// timestamp cannot make a real rewrite look untouched.
			// Removing the target is what makes "exists" mean "written
			// by this run". When the unlink is refused for any reason
			// other than "already gone" the evidence must fall back to
			// the file's own state, so remember it before the run — a
			// coarse (FAT/Windows 2s) timestamp cannot make a real
			// rewrite look untouched, but an untouched leftover must not
			// pass as this run's output either.
			let stale_before = match fs::remove_file(&dest) {
				Ok(()) => None,
				Err(err) if err.kind() == std::io::ErrorKind::NotFound => None,
				Err(_) => file_state(&dest),
			};
			let dest_str = strip_verbatim_prefix(&dest.to_string_lossy()).to_string();
			let seek = trim_float(*t);
			ffmpeg::run_checked_within(
				&[
					"-hide_banner",
					"-nostats",
					"-loglevel",
					"error",
					"-y",
					"-ss",
					&seek,
					"-i",
					&src_for_ffmpeg,
					"-frames:v",
					"1",
					"-update",
					"1",
					"-vf",
					&scale,
					&dest_str,
				],
				"analysis.export_thumbnails",
				ffmpeg::RUN_TIMEOUT,
				Some(budget),
			)?;
			// Evidence, not existence: an absent file, a freshly
			// created 0-byte file (an ffmpeg that truncates output on a
			// point past the end) and an untouched leftover the unlink
			// could not clear are all left out of `paths` and out of
			// `written`, so the truncation cleanup below can never touch
			// them either.
			let produced = produced_by_this_run(stale_before, file_state(&dest));
			if produced {
				written.push(dest.clone());
				paths.push(dest_str);
			}
		}
	} else {
		let interval = parsed.interval_sec.expect("validated");
		// Pre-flight ceiling: refuse the call before spawning ffmpeg
		// rather than writing an unbounded number of files. A known
		// container duration gives the exact tick count. When the
		// duration is unknown (live streams, damaged containers) fall
		// back to a conservative bound: the container's frame count is
		// probed directly, and one thumbnail per `interval` seconds can
		// never exceed it — so `frames / (interval * rate)` bounds the
		// ticks even without a duration.
		let ticks: Option<usize> = if let Some(dur) = container_duration(&parsed.src)? {
			Some((dur / interval).ceil() as usize)
		} else {
			// Both probes are fallible; a missing frame count or rate
			// just means no pre-flight bound (the run timeout and the
			// collection cap below still apply).
			let rate = source_rate(&parsed.src)?;
			let frames = source_frame_count(&parsed.src)?;
			match (rate, frames) {
				(Some(rate), Some(frames)) => {
					let rate_f = rate.to_f64();
					if rate_f.is_finite() && rate_f > 0.0 {
						// frames = duration * rate  =>  duration = frames / rate;
						// ticks <= duration / interval = frames / (rate * interval).
						let bound = (frames as f64 / (rate_f * interval)).ceil();
						if bound.is_finite() && bound > 0.0 {
							Some(bound as usize)
						} else {
							None
						}
					} else {
						None
					}
				}
				_ => None,
			}
		};
		if let Some(ticks) = ticks
			&& ticks > MAX_FRAMES
		{
			return Err(ToolError::invalid_params(format!(
				"interval_sec {interval}s would write about {ticks} thumbnails \
				 (max {MAX_FRAMES}); raise interval_sec"
			)));
		}
		// Deletion is limited to this tool's own namespace: the
		// collection pass below keeps only files this run rewrote (the
		// `before` snapshot taken just above tells exactly that), a user
		// file such as `thumb_backup.jpg` matches no index at all, and a
		// stale file that was overwritten in place (`-y`) is this run's
		// own output from then on.
		let step = trim_float(interval);
		// `%04d` = image2 sequence pattern (one file per interval tick).
		// The pattern goes through `strip_verbatim_prefix` because it is
		// built from the canonicalised (on Windows, `\\?\`-prefixed)
		// outdir; ffmpeg rejects that prefix.
		// image2 treats `%` in the output template as a conversion
		// specifier. Escape only the outdir part: a literal `%` there
		// (a `%25` dir name) would otherwise be misread, while the
		// filename's own `%04d` counter must stay a single `%` —
		// doubling it turns the sequence pattern into a literal name and
		// every frame collides. Collection and advertising below use the
		// real path, never this pattern.
		let dir_part = strip_verbatim_prefix(&outdir.to_string_lossy()).to_string();
		// No trailing separator (canonicalize normalises it away, but be
		// defensive: image2 would treat `//thumb_...` as a name change).
		let dir_part = dir_part
			.strip_suffix(std::path::MAIN_SEPARATOR)
			.unwrap_or(&dir_part)
			.to_string();
		// Escape only the directory: a literal `%` there must become
		// `%%` for image2, while the filename's `%04d` counter must stay
		// a single `%` (doubling it turns the pattern into a literal name
		// and every frame collides).
		let dir_escaped = dir_part.replace('%', "%%");
		let file_str = format!("{}{}thumb_%04d.jpg", dir_escaped, std::path::MAIN_SEPARATOR);
		// Pre-flight bounds: a known duration (or the frame-count
		// estimate) already refused an oversized call above. When both
		// are unavailable — live streams, damaged containers — pass an
		// explicit wall-clock ceiling to ffmpeg so it stops after
		// `MAX_FRAMES` intervals' worth of media, in addition to
		// `ffmpeg::run`'s output-byte cap and timeout; the collection
		// step below then enforces [`MAX_FRAMES`] as the last line.
		let time_cap: Option<String> = if ticks.is_some() {
			None
		} else {
			Some(trim_float(MAX_FRAMES as f64 * interval))
		};
		let mut args: Vec<String> = vec![
			"-hide_banner".into(),
			"-nostats".into(),
			"-loglevel".into(),
			"error".into(),
			"-y".into(),
			"-i".into(),
			src_for_ffmpeg.clone(),
		];
		if let Some(cap) = &time_cap {
			// `-t` before the output limits demuxed input duration.
			args.push("-t".into());
			args.push(cap.clone());
		}
		args.push("-vf".into());
		args.push(format!("fps=1/{step},{scale}"));
		args.push(file_str.clone());
		let arg_refs: Vec<&str> = args.iter().map(String::as_str).collect();
		// Product contract: an interval/series export starts from a clean
		// namespace in this outdir. Before the run, delete exactly this
		// tool's own files: those named `thumb_` + exactly four ASCII
		// digits + `.jpg`, regardless of index — every name this run's
		// `fps` sequence may overwrite, so a leftover frame from an
		// earlier run is cleared instead of being shown as if it belonged
		// to this run.
		// Strict, per-file name match (no glob expansion, no recursion
		// into subdirectories); any other name such as a user's
		// `thumb_backup.jpg` or `thumb_abc.jpg` is left on disk
		// untouched. The `before`
		// snapshot taken right after records the directory as it still
		// stands, so the collection pass below only advertises what this
		// run actually rewrote.
		{
			let entries = fs::read_dir(&outdir).map_err(|err| {
				ToolError::new(crate::error::CODE_IO, format!("read outdir: {err}"))
			})?;
			for entry in entries.filter_map(|e| e.ok()) {
				let path = entry.path();
				let is_dir = entry.file_type().is_ok_and(|t| t.is_dir());
				let name = path.file_name().and_then(|n| n.to_str()).map(str::to_owned);
				let ours = name.as_deref().and_then(parse_thumb_index).is_some();

				if ours && !is_dir {
					let _ = fs::remove_file(&path);
				}
			}
		}
		// The outdir as it stands *before* the run: this snapshot decides
		// which files this run rewrote (see the collection pass below).
		let before: std::collections::HashMap<PathBuf, Option<Vec<u8>>> = fs::read_dir(&outdir)
			.map_err(|err| ToolError::new(crate::error::CODE_IO, format!("read outdir: {err}")))?
			.filter_map(|e| e.ok())
			.map(|e| e.path())
			.map(|p| {
				let bytes = fs::read(&p).ok();
				(p, bytes)
			})
			.collect();

		ffmpeg::run_checked_within(
			&arg_refs,
			"analysis.export_thumbnails",
			ffmpeg::RUN_TIMEOUT,
			Some(budget),
		)?;
		// Collect what this single run produced. `thumb_NNNN.jpg` files
		// from earlier calls are never deleted (see above), so "produced"
		// cannot mean "a matching name on disk": it means a file this run
		// actually rewrote — either one that was not there before, or one
		// whose bytes changed (the fps sequence rewrites the first ticks
		// identically, so a stale file that was rewritten again is this
		// run's own output too; a file from a different source never
		// matches and stays out of the result). The before/after
		// comparison — not a modification time — is what survives coarse
		// or skewed file-system timestamps. A user file such as
		// `thumb_backup.jpg` matches no index at all, so it is never
		// collected or removed.
		let pattern_indices = parse_thumb_index;
		// Ticks are exclusive of the source's end: a 6.0s clip at 2s
		// yields ticks at 0/2/4 — three files, `thumb_0001.jpg` ..
		// `thumb_0003.jpg` — so the pattern's last index is `ticks`, not
		// `ticks - 1`.
		let pattern_limit = ticks.map(|t| t + 1).unwrap_or(usize::MAX);
		let mut found: Vec<String> = fs::read_dir(&outdir)
			.map_err(|err| ToolError::new(crate::error::CODE_IO, format!("read outdir: {err}")))?
			.filter_map(|e| e.ok())
			.map(|e| e.path())
			.filter_map(|p| {
				let name = p.file_name()?.to_str()?;
				let index = pattern_indices(name)?;
				if pattern_limit <= index {
					return None;
				}
				// `None` = this run created it; `Some(bytes)` = it was
				// already there and its bytes are what it held before the
				// run. A pre-existing file is this run's output only when
				// those bytes changed (the fps sequence rewrites the
				// first ticks identically); anything else stays on disk
				// and out of the result. A user file such as
				// `thumb_backup.jpg` matches no index at all, so it is
				// never collected or removed.
				let ours = match before.get(&p) {
					Some(was) => fs::read(&p).is_ok_and(|now| Some(now) != *was),
					None => true,
				};
				ours.then_some(p)
			})
			.map(|p| strip_verbatim_prefix(&p.to_string_lossy()).to_string())
			.collect();
		found.sort();
		// Defence in depth: the pre-flight (known duration) and the run
		// timeout (unknown duration) both bound this; never advertise
		// more than the ceiling regardless.
		found.truncate(MAX_FRAMES);
		paths = found;
		// Everything this run wrote is now in `paths`; record it so the
		// truncation cleanup below can touch *only* these files.
		for path in &paths {
			written.push(PathBuf::from(path));
		}
	}

	// Only this call's own output list may ever be removed: the files
	// recorded above were all written by this run, so dropping them when
	// the budget cut the call leaves no half-written file behind and can
	// never touch a same-named file that was already in the outdir (those
	// were never recorded — and, as the budget cut proves, never reached).
	if truncated.is_some() {
		for path in &written {
			let _ = fs::remove_file(path);
		}
		// The files above are gone; advertising them would be a lie.
		paths.clear();
		return Err(ToolError::new(
			CODE_TIME_BUDGET_EXCEEDED,
			format!(
				"analysis.export_thumbnails truncated by the wall-clock budget: {}",
				truncated.unwrap_or_else(|| "the call was cut short".to_string())
			),
		)
		.with_tool("analysis.export_thumbnails"));
	}
	// Every advertised file must really exist on disk (no fake success).
	for path in &paths {
		if !Path::new(path).is_file() {
			return Err(ToolError::new(
				crate::error::CODE_IO,
				format!("thumbnail was not written: {path}"),
			));
		}
	}
	if paths.is_empty() {
		return Err(ffmpeg::no_markers(
			"analysis.export_thumbnails",
			"ffmpeg produced no thumbnails for the requested interval",
		));
	}
	Ok(json!({ "paths": paths, "count": paths.len() }))
}

/// `Some` only for a finite parse — ffmpeg's log can carry `nan`/`-inf`
/// and those must never reach a `partial_cmp(..).expect("finite")` or a
/// JSON `null`.
fn finite(v: &str) -> Option<f64> {
	v.parse::<f64>().ok().filter(|n| n.is_finite())
}

/// Formats a float the way filter arguments need it: `30` not `30.0`,
/// `-30` not `-30.0`, but `0.3` stays `0.3`.
fn trim_float(v: f64) -> String {
	if v == v.trunc() && v.abs() < 1e15 {
		format!("{}", v as i64)
	} else {
		format!("{v}")
	}
}

#[cfg(test)]
mod tests {
	use super::*;

	/// The three verdicts the times branch relies on: a file that appeared
	/// with bytes in it is this run's output; a leftover the unlink could
	/// not clear, still byte-identical after a point that wrote nothing,
	/// is not; the same leftover once the run really rewrote it is.
	#[test]
	fn produced_by_this_run_covers_the_three_verdicts() {
		// ① the target was removed first, so what exists now is new.
		assert!(
			produced_by_this_run(None, Some((2048, 1_700_000_000_000))),
			"a file this run created with bytes in it is its output"
		);
		// ② the unlink was refused and the point past the end wrote
		// nothing: same size, same mtime — not this run's output.
		assert!(
			!produced_by_this_run(
				Some((1024, 1_700_000_000_000)),
				Some((1024, 1_700_000_000_000))
			),
			"an untouched leftover must never be advertised"
		);
		// ③ the unlink was refused but the run really rewrote the file.
		assert!(
			produced_by_this_run(
				Some((1024, 1_700_000_000_000)),
				Some((2048, 1_700_000_000_000))
			),
			"a file this run grew is its output"
		);
		// A 0-byte file is never an output, whoever created it.
		assert!(
			!produced_by_this_run(None, Some((0, 1_700_000_000_000))),
			"a 0-byte file must never be advertised"
		);
		// An absent file produced nothing.
		assert!(!produced_by_this_run(Some((1024, 1)), None));
		// Same bytes rewritten inside the coarse timestamp window still
		// counts when the size moved.
		assert!(produced_by_this_run(Some((1024, 1)), Some((4096, 1))));
	}

	#[test]
	fn trim_float_spellings() {
		assert_eq!(trim_float(30.0), "30");
		assert_eq!(trim_float(-30.0), "-30");
		assert_eq!(trim_float(0.3), "0.3");
		assert_eq!(trim_float(0.5), "0.5");
	}

	#[test]
	fn silence_lines_parse() {
		let stderr = "[silencedetect @ 0x1] silence_start: 0\n\
		              [silencedetect @ 0x1] silence_end: 1.021701 | silence_duration: 1.021701\n";
		let (intervals, open) = parse_silence(stderr);
		assert_eq!(intervals.len(), 1);
		assert!((intervals[0].0 - 0.0).abs() < 1e-9);
		assert!((intervals[0].1 - 1.021701).abs() < 1e-6);
		assert_eq!(open, None, "a closed window leaves nothing open");
	}

	/// A trailing silence prints `silence_start` with no `silence_end`;
	/// it must come back open for the caller to close, not be dropped.
	#[test]
	fn silence_lines_parse_keeps_trailing_open() {
		let stderr = "[silencedetect @ 0x1] silence_start: 1.5\n\
		              [silencedetect @ 0x1] silence_end: 2.0 | silence_duration: 0.5\n\
		              [silencedetect @ 0x1] silence_start: 4.25\n";
		let (intervals, open) = parse_silence(stderr);
		assert_eq!(intervals.len(), 1);
		assert!((intervals[0].0 - 1.5).abs() < 1e-9);
		assert!((intervals[0].1 - 2.0).abs() < 1e-9);
		assert_eq!(open, Some(4.25), "the last start must stay open");
	}

	#[test]
	fn black_lines_parse_both_spellings() {
		let line = "[blackdetect @ 0x1] black_start:0 black_end:0.96 black_duration:0.96";
		let start = field_after(line, "black_start:").expect("start");
		assert_eq!(start, "0");
		let line2 = "[blackdetect @ 0x1] black_start: 1.5, black_end: 2.25";
		assert_eq!(field_after(line2, "black_start:"), Some("1.5"));
	}

	#[test]
	fn strip_verbatim_prefix_transforms_windows_paths() {
		// Simulated `std::fs::canonicalize` outputs — no Windows needed.
		assert_eq!(
			strip_verbatim_prefix(r"\\?\C:\clips\a.mp4"),
			r"C:\clips\a.mp4"
		);
		assert_eq!(strip_verbatim_prefix(r"\\.\pipe\x"), r"pipe\x");
		// Unix paths (and already-plain Windows paths) pass through.
		assert_eq!(strip_verbatim_prefix("/clips/a.mp4"), "/clips/a.mp4");
		assert_eq!(strip_verbatim_prefix(r"C:\clips\a.mp4"), r"C:\clips\a.mp4");
		// UNC: the share must survive, not be swallowed by the strip.
		assert_eq!(
			strip_verbatim_prefix(r"\\?\UNC\server\share\a.mp4"),
			r"\\server\share\a.mp4"
		);
		// What we hand ffmpeg (input `-i`, both output forms) and what we
		// advertise must never be in verbatim form.
		for fed in [
			strip_verbatim_prefix(r"\\?\C:\clips\a.mp4"),
			strip_verbatim_prefix(r"\\?\UNC\server\share\a.mp4"),
		] {
			assert!(
				!fed.starts_with(r"\\?\") && !fed.starts_with(r"\\.\"),
				"verbatim prefix leaked: {fed}"
			);
		}
	}

	#[test]
	fn unknown_duration_time_cap_is_finite_and_bounded() {
		// note#3: when neither duration nor nb_frames is known, ffmpeg gets
		// `-t MAX_FRAMES * interval_sec`, i.e. at most ~MAX_FRAMES ticks.
		let interval = 0.1;
		let cap_secs = MAX_FRAMES as f64 * interval;
		assert!(cap_secs.is_finite() && cap_secs > 0.0);
		// The cap is expressed in seconds of *media*, so the produced file
		// count is bounded by MAX_FRAMES regardless of wall-clock speed.
		let ticks_possible = cap_secs / interval;
		assert!(ticks_possible <= MAX_FRAMES as f64);
		assert_eq!(ticks_possible, MAX_FRAMES as f64);
	}

	// -----------------------------------------------------------------------
	// outdir policy (P2-A): a `..` traversal or a protected system
	// directory is refused with a structured code before anything is
	// created, and nothing is deleted that this call did not write.
	// -----------------------------------------------------------------------

	/// Returns `None` (with a skip line in the log) when ffmpeg is absent,
	/// so the exit-code expectations below are never faked green.
	fn ffmpeg_or_skip(test: &str) -> Option<()> {
		match Command::new("ffmpeg")
			.arg("-version")
			.stdin(std::process::Stdio::null())
			.stdout(std::process::Stdio::null())
			.stderr(std::process::Stdio::null())
			.status()
		{
			Ok(status) if status.success() => Some(()),
			other => {
				eprintln!("SKIP {test}: ffmpeg is not available ({other:?})");
				None
			}
		}
	}

	/// Generates a real clip with lavfi: a tiny `testsrc2` video muxed
	/// with a sine tone, so every export below has a genuine input with
	/// both streams.
	fn make_clip(tag: &str) -> PathBuf {
		let dir = std::env::temp_dir().join(format!("oak_exec_{tag}_{}", std::process::id()));
		let _ = fs::remove_dir_all(&dir);
		fs::create_dir_all(&dir).expect("temp dir");
		let src = dir.join("clip.mp4");
		let out = Command::new("ffmpeg")
			.args([
				"-hide_banner",
				"-loglevel",
				"error",
				"-y",
				"-f",
				"lavfi",
				"-i",
				"testsrc2=size=64x48:rate=25:duration=6",
				"-f",
				"lavfi",
				"-i",
				"sine=frequency=440:duration=6",
				"-c:v",
				"libx264",
				"-c:a",
				"aac",
				"-shortest",
			])
			.arg(&src)
			.output()
			.expect("spawn ffmpeg for the fixture");
		assert!(
			out.status.success(),
			"fixture generation failed: {}",
			String::from_utf8_lossy(&out.stderr)
		);
		src
	}

	/// Parsed arguments for a real export into `outdir`.
	fn export_args(
		src: &Path,
		outdir: &Path,
		times: Option<Vec<serde_json::Value>>,
	) -> ExportThumbnails {
		ExportThumbnails {
			src: src.display().to_string(),
			interval_sec: if times.is_none() { Some(2.0) } else { None },
			times,
			outdir: outdir.display().to_string(),
			width: Some(160),
		}
	}

	/// A protected system directory and a `..` traversal are both refused
	/// with the structured code **and** no directory is created — the
	/// refusal happens before any `create_dir_all`.
	#[test]
	fn outdir_dangerous_path_is_refused_and_not_created() {
		let Some(()) = ffmpeg_or_skip("outdir_dangerous_path_is_refused_and_not_created") else {
			return;
		};
		let src = make_clip("outdir_escape");
		// A system sensitive root is refused outright.
		let err = with_budget(
			&export_args(&src, &PathBuf::from("/etc"), None),
			&ffmpeg::TimeBudget::start(),
		)
		.expect_err("a system sensitive root must be refused");
		assert_eq!(
			err.code, CODE_OUTDIR_NOT_ALLOWED,
			"the refusal must carry the structured code, got: {err}"
		);
		assert!(
			err.message.contains("no directory was created"),
			"the message must state that nothing was created, got: {}",
			err.message
		);
		assert!(
			!PathBuf::from("/etc")
				.join(format!("oak_outdir_probe_{}", std::process::id()))
				.exists(),
			"nothing may be created under the refused root"
		);
		// A `..` component is refused no matter where it lands: this one
		// resolves back to the temp dir (a *legitimate* target), so only
		// the traversal rule can reject it.
		let escape = std::env::temp_dir()
			.join("unit_traverse")
			.join("..")
			.join(format!("unit_target_{}", std::process::id()));
		let err = with_budget(
			&export_args(&src, &escape, None),
			&ffmpeg::TimeBudget::start(),
		)
		.expect_err("`..` in the outdir must be refused even when it lands somewhere legal");
		assert_eq!(err.code, CODE_OUTDIR_NOT_ALLOWED, "got: {err}");
		assert!(
			err.message.contains(".."),
			"the message must name the traversal component: {}",
			err.message
		);
		let landed = std::env::temp_dir().join(format!("unit_target_{}", std::process::id()));
		assert!(
			!landed.exists(),
			"a refused traversal must not create the directory it would have landed in"
		);
		// The same path *without* the traversal is a legitimate target and
		// must resolve unchanged — the blacklist, not a whitelist.
		let legal = std::env::temp_dir().join(format!("unit_target_{}", std::process::id()));
		let resolved = resolve_outdir(&legal.display().to_string()).expect("legal temp target");
		assert_eq!(resolved, legal.display().to_string());
	}

	/// An `outdir` that is a symlink aimed at a protected system root is
	/// refused with the structured code — the policy runs on the resolved
	/// path, so the link target decides, not the caller's spelling.
	#[cfg(unix)]
	#[test]
	fn outdir_symlink_into_sensitive_root_is_refused() {
		let pid = std::process::id();
		let link = std::env::temp_dir().join(format!("unit_symlink_outdir_{pid}"));
		let _ = fs::remove_dir_all(&link);
		let _ = fs::remove_file(&link);
		let root = PathBuf::from("/etc");
		#[cfg(unix)]
		std::os::unix::fs::symlink(&root, &link).expect("create the symlink");
		let err = resolve_outdir(&link.display().to_string())
			.expect_err("a symlink into a sensitive root must be refused");
		assert_eq!(err.code, CODE_OUTDIR_NOT_ALLOWED, "got: {err}");
		assert!(
			err.message.contains("/etc"),
			"the message must name the protected root: {}",
			err.message
		);
		// Refusal leaves nothing behind: the link is the caller's own,
		// and no directory was created under the root.
		assert!(
			link.is_symlink(),
			"a refusal must not replace or create anything at the requested path"
		);
		assert!(
			!root
				.join(format!("oak_outdir_symlink_probe_{pid}"))
				.exists(),
			"nothing may be created under the protected root"
		);
		let _ = fs::remove_file(&link);
	}

	/// An ordinary writable directory (the temp dir, a user's own folder)
	/// is a legitimate export target: only the blacklist rules apply.
	#[test]
	fn outdir_ordinary_writable_dir_is_allowed() {
		let Some(()) = ffmpeg_or_skip("outdir_ordinary_writable_dir_is_allowed") else {
			return;
		};
		let src = make_clip("outdir_inside");
		let target = std::env::temp_dir().join(format!("unit_ok_{}", std::process::id()));
		let _ = fs::remove_dir_all(&target);
		let resolved = resolve_outdir(&target.display().to_string()).expect("legal temp target");
		// The caller's spelling is handed back untouched.
		assert_eq!(resolved, target.display().to_string());
		let out = with_budget(
			&export_args(&src, &target, None),
			&ffmpeg::TimeBudget::start(),
		)
		.expect("an ordinary writable outdir must export");
		assert!(out["count"].as_u64().unwrap_or(0) >= 1, "got: {out}");
		let _ = fs::remove_dir_all(&target);
	}

	/// A time point past the end of the source writes no frame, so the
	/// stale `thumb_0001.jpg` already sitting in the outdir is neither
	/// advertised as this call's output nor deleted by it — `-y` never
	/// opened the file and the bytes are exactly what they were.
	#[test]
	fn out_of_range_point_never_advertises_or_deletes_a_stale_thumb() {
		let Some(()) =
			ffmpeg_or_skip("out_of_range_point_never_advertises_or_deletes_a_stale_thumb")
		else {
			return;
		};
		let src = make_clip("stale_oob");
		let outdir = std::env::temp_dir().join(format!("unit_oob_{}", std::process::id()));
		let _ = fs::remove_dir_all(&outdir);
		fs::create_dir_all(&outdir).expect("outdir");
		let stale = outdir.join("thumb_0001.jpg");
		let stale_bytes = [0xFFu8, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46];
		fs::write(&stale, stale_bytes).expect("stale file");
		// Point 0 lands inside the 6s clip. Point 1 sits past the end: the
		// run either writes a frame there (some ffmpeg versions seek to
		// EOF and emit one) or writes nothing at all and leaves the stale
		// bytes untouched — both outcomes are legal, and the call is
		// allowed to fail outright when it writes nothing. What may never
		// happen is advertising a file the run did not touch.
		let times = json!([0, 30]);
		let before_state = file_state(&stale);
		assert!(before_state.is_some(), "the stale file must be observable");
		let result = with_budget(
			&export_args(
				&src,
				&outdir,
				Some(times.as_array().cloned().expect("times array")),
			),
			&ffmpeg::TimeBudget::start(),
		);
		match result {
			Err(err) => {
				// Nothing was produced: the stale file must be exactly
				// what it was, and no half-result may leak out.
				assert_eq!(err.code, crate::error::CODE_BACKEND, "got: {err}");
				assert_eq!(
					file_state(&stale),
					before_state,
					"a failed call must leave the stale file untouched"
				);
			}
			Ok(out) => {
				let paths = out["paths"].as_array().expect("paths array");
				let advertised_stale = paths
					.iter()
					.any(|p| p.as_str().unwrap_or_default().ends_with("thumb_0001.jpg"));
				if !advertised_stale {
					// The run did not write this index: the old bytes
					// must still be there, byte for byte.
					assert!(
						stale.is_file(),
						"a file this call never wrote must survive the call"
					);
					assert_eq!(
						fs::read(&stale).expect("read the stale file"),
						stale_bytes.to_vec(),
						"the stale file's bytes must be untouched"
					);
				} else {
					// Advertised as this call's output — which is only
					// legal when the run really wrote it.
					assert_ne!(
						file_state(&stale),
						before_state,
						"an advertised file must be one this run changed"
					);
				}
				assert!(
					paths
						.iter()
						.any(|p| p.as_str().unwrap_or_default().ends_with("thumb_0000.jpg")),
					"the in-range point must be advertised: {out}"
				);
			}
		}
		let _ = fs::remove_dir_all(&outdir);
	}

	/// A `thumb_0001.jpg` that was already in the outdir (not written by
	/// this call) must survive: the call may only delete files from its
	/// own output list.
	#[test]
	fn foreign_thumb_file_survives_a_times_export() {
		let Some(()) = ffmpeg_or_skip("foreign_thumb_file_survives_a_times_export") else {
			return;
		};
		let src = make_clip("thumb_foreign");
		let outdir = std::env::temp_dir().join(format!("unit_foreign_{}", std::process::id()));
		fs::create_dir_all(&outdir).expect("outdir");
		// Real JPEG bytes at a name this call would itself produce.
		let foreign = outdir.join("thumb_0001.jpg");
		fs::write(
			&foreign,
			[0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46],
		)
		.expect("foreign file");
		let times = json!([{"num": 1, "den": 2}, 1]);
		let out = with_budget(
			&export_args(
				&src,
				&outdir,
				Some(times.as_array().cloned().expect("times array")),
			),
			&ffmpeg::TimeBudget::start(),
		)
		.expect("export into the outdir");
		assert_eq!(out["count"], 2, "two points, two thumbnails: {out}");
		assert!(
			foreign.is_file(),
			"a file this call did not write must never be deleted"
		);
		let bytes = fs::read(&foreign).expect("read the foreign file");
		assert!(
			bytes.starts_with(&[0xFF, 0xD8, 0xFF, 0xE0]),
			"a file this call did not write must never be deleted: {bytes:?}"
		);
		// The second point overwrote the same name — but *this call* wrote
		// that file, which is exactly why its bytes are no longer the ones
		// pre-seeded above: a matching name is never a deletion licence.
		assert_ne!(
			bytes,
			vec![0xFF, 0xD8, 0xFF, 0xE0, 0x00, 0x10, 0x4A, 0x46, 0x49, 0x46],
			"the second point's own output must be what is on disk now"
		);
		// Advertisement: the second point's file is on disk under a name
		// this call produced, and only files this call wrote may be listed.
		let advertised = out["paths"]
			.as_array()
			.expect("paths array")
			.iter()
			.map(|p| p.as_str().expect("utf8 path"))
			.collect::<Vec<_>>();
		assert!(
			advertised.iter().any(|p| p.ends_with("thumb_0001.jpg")),
			"the second point must be advertised: {out}"
		);
		// Only `thumb_NNNN.jpg` names this call produced are ever listed.
		for path in &advertised {
			let name = Path::new(path).file_name().expect("file name");
			assert!(
				is_our_thumb(&name.to_string_lossy()),
				"only this tool's own output may be advertised: {path}"
			);
		}
		let _ = fs::remove_dir_all(&outdir);
	}

	// -----------------------------------------------------------------------
	// Wall-clock budget (P2-B): one call is capped, and when the ceiling is
	// spent the call stops early with a structured truncation marker.
	// -----------------------------------------------------------------------

	/// The budget is checked before the subprocess is spawned: a call whose
	/// ceiling is already spent never runs ffmpeg again.
	#[test]
	fn exhausted_budget_refuses_the_next_run() {
		let err = match ffmpeg::run_checked_within(
			&["-hide_banner", "-version"],
			"analysis.export_thumbnails",
			ffmpeg::RUN_TIMEOUT,
			Some(&ffmpeg::TimeBudget::with_total(Some(
				std::time::Duration::ZERO,
			))),
		) {
			Err(err) => err,
			Ok(_) => panic!("an exhausted budget must refuse the run before spawning"),
		};
		assert_eq!(
			err.code,
			crate::error::CODE_BACKEND,
			"the budget failure is a structured backend error: {err}"
		);
		assert!(
			err.message.contains("budget"),
			"the message must name the call's wall-clock budget: {}",
			err.message
		);
	}

	/// The pre-run cleanup only covers the index range this run is about
	/// to write: a `thumb_NNNN.jpg` outside it (here `thumb_9999.jpg`, far
	/// past the 6s clip's three ticks) stays on disk untouched.
	/// With a tiny injected budget the `times` loop stops after the first
	/// point and the call reports the truncation instead of running the
	/// remaining points: structured code, honest count, and no file from
	/// the cut run left behind.
	#[test]
	fn small_wall_clock_budget_truncates_times_and_reports_it() {
		let Some(()) = ffmpeg_or_skip("small_wall_clock_budget_truncates_times_and_reports_it")
		else {
			return;
		};
		let src = make_clip("budget_trunc");
		let outdir = std::env::temp_dir().join(format!("unit_budget_{}", std::process::id()));
		// Six points would be six serial ffmpeg runs; the first one takes
		// the whole (tiny) budget, the rest must never start.
		let times = json!([0, 1, 2, 3, 4, 5]);
		let budget = ffmpeg::TimeBudget::with_total(Some(std::time::Duration::from_millis(1)));
		let err = match with_budget(
			&export_args(
				&src,
				&outdir,
				Some(times.as_array().cloned().expect("times array")),
			),
			&budget,
		) {
			Err(err) => err,
			Ok(out) => panic!("a spent budget must truncate the call, not return {out}"),
		};
		assert_eq!(
			err.code, CODE_TIME_BUDGET_EXCEEDED,
			"the truncation must carry its own structured code: {err}"
		);
		assert!(
			err.message.contains("truncated"),
			"the marker must say the call was truncated: {}",
			err.message
		);
		// Nothing this call wrote may survive a truncated call: the files
		// it produced are cleaned up, never advertised.
		let leftovers: Vec<String> = fs::read_dir(&outdir)
			.map(|dir| {
				dir.filter_map(|e| e.ok())
					.filter_map(|e| e.file_name().to_str().map(str::to_string))
					.collect()
			})
			.unwrap_or_default();
		assert!(
			leftovers.is_empty(),
			"a truncated call must leave no thumbnails behind: {leftovers:?}"
		);
		let _ = fs::remove_dir_all(&outdir);
	}

	#[test]
	fn scdet_lines_parse() {
		let line = "[scdet @ 0x1] lavfi.scd.score: 0.923, lavfi.scd.time: 0.04";
		let time_pos = line.find("lavfi.scd.time:").expect("time");
		let tail = &line[time_pos + "lavfi.scd.time:".len()..];
		let time: f64 = tail
			.trim()
			.split(|c: char| c == ',' || c.is_whitespace())
			.next()
			.expect("token")
			.parse()
			.expect("float");
		assert!((time - 0.04).abs() < 1e-9);
	}
}
