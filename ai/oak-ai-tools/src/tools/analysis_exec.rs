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
use std::sync::OnceLock;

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
	if output.stdout_truncated {
		return Err(truncated_probe(src));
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
	if output.stdout_truncated {
		return Err(truncated_probe(src));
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
	if output.stdout_truncated {
		return Err(truncated_probe(src));
	}
	let text = output.stdout.trim();
	if text.is_empty() || text.starts_with("N/A") {
		return Ok(None);
	}
	Ok(text.parse::<u64>().ok().filter(|n| *n > 0))
}

/// ffprobe stdout hit the byte cap: name the real cause, not a parse failure (P3-2).
fn truncated_probe(src: &str) -> ToolError {
	ToolError::new(
		crate::error::CODE_BACKEND,
		format!("ffprobe output truncated for '{src}'"),
	)
}

/// One bounded `ffprobe` run: `timeout` seconds and at most
/// [`ffmpeg::MAX_CAPTURE_BYTES`] of output, so a hostile or looping input
/// cannot pin the caller forever or exhaust memory.
fn ffprobe_checked(args: &[&str], src: &str) -> Result<ffmpeg::BoundedOutput, ToolError> {
	let mut cmd = std::process::Command::new("ffprobe");
	// Same input rule as every other subprocess here: `-protocol_whitelist
	// file` directly before `-i`, so a playlist-style input cannot make
	// the probe fetch a URL or a network share.
	for arg in ffmpeg::local_only_args(args) {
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
			"ebur128=peak=true:framelog=verbose",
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

/// The [`SENSITIVE_ROOTS`] as they appear on *this* machine: each root
/// canonicalised once (its literal spelling kept when it does not
/// resolve), so [`check_outdir_policy`] can match a path that arrived
/// canonicalised from either side — macOS's `/etc` is `/private/etc`,
/// and matching only the literal spelling would let an export in.
fn canonical_root_spellings() -> &'static Vec<String> {
	static SPELLINGS: OnceLock<Vec<String>> = OnceLock::new();
	SPELLINGS.get_or_init(|| {
		SENSITIVE_ROOTS
			.iter()
			.flat_map(|root| {
				let canonical = Path::new(root)
					.canonicalize()
					.map(|p| p.to_string_lossy().into_owned())
					.unwrap_or_else(|_| (*root).to_string());
				let mut pair = vec![(*root).to_string()];
				if canonical != *root {
					pair.push(canonical);
				}
				pair
			})
			.collect()
	})
}

/// The two rules that decide whether an `outdir` may be written into.
///
/// * **No traversal**: a `..` component is refused outright, so a path
///   can never climb out of the directory the caller named — and since
///   the check runs on the *resolved* path, a symlink pointing at a
///   sensitive root is refused by the second rule instead. The rules
///   see the path the way [`std::fs::canonicalize`] spells it, so a
///   Windows verbatim prefix (`\\?\`, `\\?\UNC\`) is stripped
///   before any comparison: without that the prefix would hide the
///   real drive letter and a protected directory would look like an
///   ordinary name.
/// * **No sensitive root**: the resolved path must not be one of the
///   [`SENSITIVE_ROOTS`] (or a directory inside them).
///
/// Everything else — the temp dir, the user's own directories, a project
/// directory — is a legitimate export target and passes.
pub fn check_outdir_policy(requested: &str, resolved: &Path) -> Result<(), ToolError> {
	// A verbatim spelling is a Windows-only spelling of the very same
	// path, so it is judged by the same rules as its plain twin. Strip
	// the prefix first: `\\?\C:\Windows` must not read as a directory
	// literally named `C:`, and `\\?\UNC\server\share` must become
	// `\\server\share` (dropping `UNC` would compare the wrong name).
	let plain = strip_verbatim_prefix(requested);
	// A UNC or device spelling names the network or a kernel device,
	// not a local directory: writing an export there would push bytes
	// over SMB and leak the user's credentials on Windows. All four
	// slash forms Windows folds to a double separator are refused
	// (`\\`, `//`, `\/`, `/\` — rust-lang/rust#154164), with every
	// verbatim fold normalised first. Refused by spelling, before any
	// compare — and `resolve_outdir` runs the same rule before its
	// first `exists()` as well, so no probe ever reaches the share.
	if is_unc_or_device_spelling(requested) {
		return Err(outdir_not_allowed(
			requested,
			"it is a Windows UNC/device path, not a local directory",
		));
	}
	for component in Path::new(&plain).components() {
		if matches!(component, std::path::Component::ParentDir) {
			return Err(outdir_not_allowed(
				requested,
				"it contains a `..` path-traversal component",
			));
		}
	}
	// A caller-supplied root may not exist yet, so `canonicalize` stops
	// at its closest existing parent — the prefix that *does* resolve is
	// resolved here too, or a `/private/etc/new` outdir would compare as
	// the literal tail and miss every root spelling.
	let mut probe = resolved.to_path_buf();
	while !probe.exists() {
		let Some(parent) = probe.parent() else {
			break;
		};
		probe = parent.to_path_buf();
	}
	let resolved = match probe.canonicalize() {
		Ok(real_parent) => real_parent.join(resolved.strip_prefix(&probe).unwrap_or(Path::new(""))),
		Err(_) => resolved.to_path_buf(),
	};
	let real = resolved
		.canonicalize()
		.unwrap_or_else(|_| resolved.to_path_buf());
	let real = PathBuf::from(strip_verbatim_prefix(&real.to_string_lossy()));
	// A filesystem root (`/`, `C:\`) is a volume, not a directory to
	// export into: writing thumbnails straight into it would scatter
	// files across the system tree. A root is exactly the path with no
	// parent — and an empty path, which `resolve_outdir` already
	// refused, is guarded by the `is_absolute` half.
	if Path::new(&real).is_absolute() && Path::new(&real).parent().is_none() {
		return Err(outdir_not_allowed(
			requested,
			"it is a filesystem root, not a directory to export into",
		));
	}
	// Case-insensitive on Windows (a `c:\windows` spelling must not slip
	// past), byte-exact on Unix.
	// `SENSITIVE_ROOTS` is spelled the way a system *names* its
	// directories, but the path compared here is already canonicalised —
	// on macOS `/etc` is `/private/etc`, `/var/lib` is
	// `/private/var/lib`, and matching only the literal spelling would
	// then let an export into a protected root through. Each root is
	// therefore canonicalised once (a root that does not resolve on this
	// machine keeps its literal spelling) and *both* spellings are
	// matched, so neither the plain nor the canonical name can slip past.
	#[cfg(windows)]
	let root_names: Vec<String> = canonical_root_spellings()
		.iter()
		.map(|r| r.to_lowercase())
		.collect();
	#[cfg(windows)]
	let real_str = real.to_string_lossy().to_lowercase();
	#[cfg(not(windows))]
	let root_names: Vec<String> = canonical_root_spellings().clone();
	#[cfg(not(windows))]
	let real_str = real.to_string_lossy().into_owned();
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
	// Spelling refusal FIRST — before the very first `exists()` below.
	// On Windows `//server/share/out` (and its `\\`, `\/`, `/\` twins)
	// IS a UNC path, so probing it already hits the share: SMB fetch
	// and an NTLM hash leave the machine with zero confirmation
	// (re-review round 2 P0). Pure string rule, no filesystem touch;
	// `check_outdir_policy` keeps the same rule further down as a
	// backstop for any entry that skips this gate.
	if is_unc_or_device_spelling(requested) {
		return Err(outdir_not_allowed(
			requested,
			"it is a Windows UNC/device path, not a local directory",
		));
	}
	if requested.trim().is_empty() {
		return Err(outdir_not_allowed(requested, "the path is empty"));
	}
	// Resolve the existing part of the path first: canonicalise stops at
	// the first missing component, so this walks exactly as far as the
	// filesystem allows.
	let raw = Path::new(requested);
	let mut existing = raw.to_path_buf();
	while !path_exists(&existing) {
		let Some(parent) = existing.parent() else {
			break;
		};
		existing = parent.to_path_buf();
	}
	let real = if path_exists(&existing) {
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

/// `//?/UNC/server/share` → `\\server\share`, `//./device` →
/// `\\.\device`, `//?/C:/x` → `C:/x`. Windows resolves `//server/…`
/// exactly like `\\server\…` (rust-lang/rust#154164), so both
/// spellings must reach one decision; the drive-letter form is plain
/// local and stays as it is.
pub(crate) fn strip_verbatim_prefix(path: &str) -> String {
	// `\\?\UNC\server\share` must become `\\server\share`, not
	// `UNC\server\share` — a bare strip would drop the network share.
	if let Some(rest) = path.strip_prefix(r"\\?\UNC\") {
		return format!(r"\\{rest}");
	}
	// The same spellings with forward slashes: Windows parses
	// `//server/…` as a UNC prefix exactly like `\\server\…`
	// (rust-lang/rust#154164), so `//?/UNC/…` folds back to `\\…`
	// and `//./…` to `\\.\…` — both then hit the guard below. The
	// verbatim drive form `//?/C:/…` only loses its marker: it is a
	// local path, not a share.
	if let Some(rest) = path.strip_prefix("//?/UNC/") {
		return format!(r"\\{rest}");
	}
	if let Some(rest) = path.strip_prefix("//./") {
		return format!(r"\\.\{rest}");
	}
	if let Some(rest) = path.strip_prefix("//?/") {
		return rest.to_string();
	}
	path.strip_prefix(r"\\?\")
		.or_else(|| path.strip_prefix(r"\\.\"))
		.unwrap_or(path)
		.to_string()
}

/// True for a Windows UNC/device spelling: the four slash forms
/// Windows folds into a double separator (`\\server`, `//server`,
/// `\/server`, `/\server` — rust-lang/rust#154164), the device
/// namespaces `\\.\…`/`//./…`, and every verbatim namespace
/// `\\?\…`/`//?/…` **except** the local drive form `\\?\C:\…`
/// (`//?/C:/…` passes as well). The markers are recognised *before*
/// [`strip_verbatim_prefix`]: that strip removes `\\.\`/`\\?\`, so
/// testing after it erased the evidence — `\\.\device` passed while
/// `//./device`, folded to `\\.\device`, was refused (review P2:
/// one device, two spellings, one let through).
/// Pure string inspection: no filesystem touch, so callers may run it
/// *before* the first `exists()` — which is the whole point: probing
/// `//server/share` on Windows already hits the share (SMB/NTLM).
///
/// Single decision point for **both** gates: `ffmpeg::check_input`
/// calls this too (review P3① — the input gate used to refuse the
/// verbatim drive form the outdir gate allowed; the two now cannot
/// drift apart).
pub(crate) fn is_unc_or_device_spelling(path: &str) -> bool {
	// Device namespace: `\\.\pipe`, `//./device` — never a local file.
	if path.starts_with(r"\\.\") || path.starts_with("//./") {
		return true;
	}
	// Verbatim is local only for a drive path: `\\?\C:\x`, `//?/C:/x`.
	// `\\?\UNC\server\…` is a share and `\\?\device\…` a namespace —
	// neither starts `letter:`, so both are refused right here,
	// before any strip can fold the marker away.
	if let Some(rest) = path
		.strip_prefix(r"\\?\")
		.or_else(|| path.strip_prefix("//?/"))
	{
		let mut chars = rest.chars();
		let is_drive =
			matches!(chars.next(), Some(c) if c.is_ascii_alphabetic()) && chars.next() == Some(':');
		if !is_drive {
			return true;
		}
		// The drive form falls through to the ordinary rules below.
	}
	let plain = strip_verbatim_prefix(path);
	plain.starts_with(r"\\")
		|| plain.starts_with("//")
		|| plain.starts_with(r"\/")
		|| plain.starts_with("/\\")
}

#[cfg(test)]
std::thread_local! {
	/// Set by [`path_exists`] the moment the outdir resolution probes
	/// the filesystem; the ordering test keeps it clear to prove the
	/// UNC refusal landed before the first `exists()`.
	static FS_PROBED: std::cell::Cell<bool> = const { std::cell::Cell::new(false) };
}

/// `Path::exists` for the outdir resolution, instrumented in tests so
/// "refused before any filesystem touch" is an observable fact rather
/// than a comment. In production it is one wrapper call.
fn path_exists(path: &Path) -> bool {
	#[cfg(test)]
	FS_PROBED.with(|flag| flag.set(true));
	path.exists()
}

/// What a file looks like on disk right now: `(size, mtime)` with the
/// modification time in milliseconds since the epoch, or `None` when the
/// file is absent or unreadable. Test-only: production now proves
/// "written by this run" by producing the frame in staging instead of
/// comparing timestamps, while the tests still use the pair to show that
/// a file this call never wrote survived byte-for-byte.
#[cfg(test)]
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

/// The private directory this call writes frames into before any of them
/// reaches the caller's outdir.
///
/// It lives *inside* the outdir (`.oak-staging`, created with this call's
/// pid so two concurrent exports never share one), so committing a frame
/// is a plain `rename` on the same filesystem. [`Drop`] removes the whole
/// directory whatever happened — a successful call empties it first, and
/// an early return, a budget truncation or a panic finds it still there
/// and sweeps it away, so no half-written frame survives anywhere.
struct StagingGuard {
	dir: PathBuf,
	/// Final names this call has already published, each with a backup
	/// of the bytes that were there before (`None` when this call
	/// created the file). A call that never finished restores the
	/// backups and removes what it created: a half-finished export is
	/// not a result — and a failure may take neither the user's prior
	/// file nor its *content* with it (re-review P2b: mid-commit
	/// failure used to leave the new frame where the old bytes were).
	published: Vec<(PathBuf, Option<PathBuf>)>,
	/// Set only when the export ran to a *successful* end and every
	/// published frame is now part of the advertised result. `Drop` then
	/// keeps them; every other exit (`?`, a panic, the budget cut) finds
	/// this still clear and sweeps what this call published, so no
	/// half-finished export survives and no frame this call overwrote is
	/// left behind.
	finished: bool,
}

/// Removes `.oak-staging-*` leftovers in `outdir` that no live run can
/// own. A `kill -9` / crash skips `Drop`, so without this every killed
/// run leaves its staging directory behind forever.
///
/// Sweeping is deliberately conservative: only a directory carrying an
/// `.oak-owner` file whose pid is provably dead is removed, symlinks are
/// never followed, and anything else — a user's same-prefix backup, a
/// dir with no owner marker, a platform without `/proc` — is left
/// untouched. A leftover costs disk; a wrong `remove_dir_all` costs the
/// user's data.
fn sweep_orphan_staging(outdir: &Path) {
	let Ok(entries) = fs::read_dir(outdir) else {
		return;
	};
	for entry in entries.flatten() {
		let path = entry.path();
		let Some(name) = path.file_name().and_then(|n| n.to_str()) else {
			continue;
		};
		if !name.starts_with(".oak-staging-") {
			continue;
		}
		// `entry.file_type()` is a lstat: a symlink that merely *names* a
		// staging dir is neither traversed nor unlinked.
		let Ok(file_type) = entry.file_type() else {
			continue;
		};
		if !file_type.is_dir() {
			continue;
		}
		// Only an owner-marked directory is ever a candidate. A folder the
		// user named `.oak-staging-*` (a backup, a sibling tool's dir) has
		// no owner file and is left alone: a miss is cheap, an eaten
		// directory is not (P0 review: never delete on a hunch).
		let Ok(owner_text) = fs::read_to_string(path.join(".oak-owner")) else {
			continue;
		};
		let Some(owner) = owner_text.trim().parse::<u32>().ok() else {
			continue;
		};
		if staging_is_orphan(Some(owner)) {
			let _ = fs::remove_dir_all(&path);
		}
	}
}

/// The orphan decision, pure: only a **dead owner pid** frees the
/// directory. Without a usable owner pid there is no safe liveness
/// probe, so nothing is swept — missing a corpse beats eating a
/// directory this tool does not own (age alone cannot tell a leftover
/// from the user's own same-named backup).
fn staging_is_orphan(owner: Option<u32>) -> bool {
	#[cfg(unix)]
	if let Some(pid) = owner {
		return !process_alive(pid);
	}
	#[cfg(not(unix))]
	let _ = owner;
	// No `/proc` to ask: never sweep on a hunch.
	false
}

#[cfg(unix)]
fn process_alive(pid: u32) -> bool {
	std::path::Path::new("/proc").join(pid.to_string()).exists()
}

impl StagingGuard {
	/// Prepares the staging directory inside `outdir`.
	///
	/// Nothing here can fail the call: a directory this tool cannot
	/// create is a directory it also cannot write frames into, and the
	/// first ffmpeg run will report that with the caller's real error
	/// code instead of a pre-flight one. What matters is that the guard
	/// exists before the first run, so `Drop` covers every later exit.
	fn new(outdir: &Path) -> Self {
		// A killed earlier run (kill -9 / crash) skipped `Drop`: sweep
		// its corpse before making ours. Liveness comes from the owner
		// file written below, so a concurrent export keeps its dir.
		sweep_orphan_staging(outdir);
		// Unique per *call*, not per process: two exports of the same
		// outdir inside one process must never share a directory, or one
		// guard's `Drop` would sweep away the other's frames mid-write.
		// pid + a monotonic counter + the nanosecond clock makes the name
		// unique within a process and across processes alike.
		static CALL_SEQ: std::sync::atomic::AtomicU64 = std::sync::atomic::AtomicU64::new(0);
		let seq = CALL_SEQ.fetch_add(1, std::sync::atomic::Ordering::Relaxed);
		let nanos = std::time::SystemTime::now()
			.duration_since(std::time::UNIX_EPOCH)
			.map(|d| d.subsec_nanos())
			.unwrap_or(0);
		let dir = outdir.join(format!(
			".oak-staging-{}-{}-{}",
			std::process::id(),
			seq,
			nanos
		));
		// Only ever *this* directory, never a name the caller chose.
		// A leftover from a killed earlier call cannot share this name
		// any more, so this branch is now a defensive no-op rather than
		// the cleanup it used to be.
		if dir.exists() {
			let _ = fs::remove_dir_all(&dir);
		}
		let _ = fs::create_dir(&dir);
		// Owner pid: the next sweep can tell a live export from a
		// corpse left by kill -9.
		let _ = fs::write(dir.join(".oak-owner"), std::process::id().to_string());
		Self {
			dir,
			published: Vec::new(),
			finished: false,
		}
	}

	/// Where one target's frame is written before it is committed.
	///
	/// The staging file never carries the target's own name: the commit
	/// maps a name back to its staging twin, and a name shared with the
	/// final path would make that mapping ambiguous.
	fn stage_path(&self, dest: &Path) -> PathBuf {
		let name = dest
			.file_name()
			.map(|n| n.to_os_string())
			.unwrap_or_else(|| std::ffi::OsString::from("thumb.jpg"));
		// Unique, never the target's own name: `thumb_NNNN.jpg` already
		// exists in the outdir, so a same-named staging file would be
		// invisible to `read_dir` (hidden names are skipped) and the
		// collection would find nothing.
		let unique = format!("oak_{}", name.to_string_lossy());
		self.dir.join(unique)
	}

	/// Moves a staged frame onto its final name and returns the
	/// advertised path. The target may already hold a user's file — the
	/// rename replaces it in one step, and nothing is advertised before
	/// that step succeeded.
	fn commit(&mut self, dest: &Path) -> Result<String, ToolError> {
		let name = dest.file_name().map(|n| n.to_os_string()).ok_or_else(|| {
			ToolError::invalid_params(format!(
				"thumbnail target has no file name: {}",
				dest.display()
			))
		})?;
		let staged = self.dir.join(format!("oak_{}", name.to_string_lossy()));
		let from = strip_verbatim_prefix(&staged.to_string_lossy());
		let to = strip_verbatim_prefix(&dest.to_string_lossy());
		// A file already sitting at the target is *copied* into the
		// staging directory first — copied, not moved, so the target
		// keeps its bytes until the publish rename lands. `Drop` puts
		// these bytes back on any later failure, so a failed call
		// leaves the prior file's original content intact, not just a
		// file-shaped shell (re-review P2b). A directory at the target
		// fails the copy outright: the commit refuses to replace it.
		let backup = if dest.symlink_metadata().is_ok() {
			let bak = self.dir.join(format!("bak_{}", name.to_string_lossy()));
			let bak_plain = strip_verbatim_prefix(&bak.to_string_lossy());
			fs::copy(&to, &bak_plain).map_err(|err| {
				ToolError::new(
					crate::error::CODE_IO,
					format!(
						"cannot back up existing thumbnail {}: {err}",
						dest.display()
					),
				)
			})?;
			Some(bak_plain)
		} else {
			None
		};
		fs::rename(&from, &to).map_err(|err| {
			ToolError::new(
				crate::error::CODE_IO,
				format!("cannot publish thumbnail {}: {err}", dest.display()),
			)
		})?;
		self.published
			.push((dest.to_path_buf(), backup.map(PathBuf::from)));
		Ok(to)
	}

	/// The staging directory itself, for the ffmpeg output pattern.
	fn dir(&self) -> &Path {
		&self.dir
	}
}

impl Drop for StagingGuard {
	fn drop(&mut self) {
		// A failed restore leaves the user's only surviving copy of
		// the prior bytes inside staging: deleting the directory then
		// would turn one fault into permanent data loss (review P3②,
		// the double-fault corner). Keep the directory for manual
		// recovery; clean exits still discard it with the dir.
		let mut keep_staging = false;
		if !self.finished {
			// Every exit but a successful end: put back what this call
			// displaced and remove what it created. A target that held
			// a file before this call gets its original bytes back from
			// the backup — overwriting any frame this call had already
			// published there — so a mid-commit failure restores the
			// prior content instead of leaving the new frame behind. A
			// target this call created is not a result and goes.
			for (path, backup) in std::mem::take(&mut self.published) {
				match backup {
					Some(bak) => {
						if let Err(err) = fs::rename(&bak, &path) {
							eprintln!(
								"oak: cannot restore prior thumbnail {} from backup {}: {err} — keeping {} for manual recovery",
								path.display(),
								bak.display(),
								self.dir.display()
							);
							keep_staging = true;
						}
					}
					None => {
						if let Err(err) = fs::remove_file(&path) {
							eprintln!(
								"oak: cannot remove incomplete thumbnail {}: {err}",
								path.display()
							);
						}
					}
				}
			}
		}
		if !keep_staging {
			// Success discards every backup left in staging with the dir.
			let _ = fs::remove_dir_all(&self.dir);
		}
	}
}

#[cfg(test)]
/// Do two files differ? Sizes are compared first — a mismatch settles it
/// without touching a single byte — and only equal-size files are read,
/// in fixed 64 KiB windows, so a large file never lands in memory as a
/// whole. `None` means one of the files could not be read.
fn files_differ_in_chunks(a: &Path, b: &Path) -> Option<bool> {
	let meta_a = fs::metadata(a).ok()?;
	let meta_b = fs::metadata(b).ok()?;
	if meta_a.len() != meta_b.len() {
		return Some(true);
	}
	if meta_a.len() == 0 {
		return Some(false);
	}
	let mut left = fs::File::open(a).ok()?;
	let mut right = fs::File::open(b).ok()?;
	let mut buf_a = vec![0u8; 64 * 1024];
	let mut buf_b = vec![0u8; 64 * 1024];
	loop {
		let read_a = read_up_to(&mut left, &mut buf_a)?;
		let read_b = read_up_to(&mut right, &mut buf_b)?;
		if read_a != read_b {
			return Some(true);
		}
		if read_a == 0 {
			return Some(false);
		}
		if buf_a[..read_a] != buf_b[..read_a] {
			return Some(true);
		}
	}
}

#[cfg(test)]
/// Reads up to `buf.len()` bytes, treating a short read as "as much as
/// there was". `None` on an error the caller should not paper over.
fn read_up_to(file: &mut fs::File, buf: &mut [u8]) -> Option<usize> {
	use std::io::Read;
	let mut filled = 0;
	while filled < buf.len() {
		match file.read(&mut buf[filled..]) {
			Ok(0) => break,
			Ok(n) => filled += n,
			Err(err) if err.kind() == std::io::ErrorKind::Interrupted => continue,
			Err(_) => return None,
		}
	}
	Some(filled)
}

/// Removes `thumb_NNNN.jpg` files whose index is past what this run
/// committed — the leftovers of an earlier export that this run's
/// namespace no longer covers.
///
/// Strict, single-level, non-recursive predicate: only `thumb_` + exactly
/// four ASCII digits + `.jpg`, only regular files, only indices
/// `>= keep`. Called *after* every frame of this run is on disk, and
/// only on the success path: a truncated or failed call never touches
/// the old frames. A user file such as `thumb_backup.jpg` matches no
/// index and is never a candidate.
/// **Interval mode only** (re-review 12-15 #2): everything that mode
/// advertised is on disk, so only the leftovers of an *earlier,
/// longer* export — indices past the largest one this run produced —
/// may go. `times` mode names its points explicitly and never calls
/// this: a `thumb_NNNN.jpg` at another index is the user's file, not
/// this call's residue.
///
/// A `paths` list that produced nothing (an error path, a truncation)
/// removes nothing: the bound would be "the largest index ever", and
/// there is nothing this call may claim to have superseded.
fn clear_residual_beyond_last_produced(outdir: &Path, paths: &[String]) {
	let Some(max_produced) = paths
		.iter()
		.filter_map(|p| {
			Path::new(p)
				.file_name()
				.and_then(|n| n.to_str())
				.and_then(parse_thumb_index)
		})
		.max()
	else {
		return;
	};
	clear_older_thumbs_beyond(outdir, max_produced);
}

/// The error a failed run reports: the call-level ceiling is what
/// stopped it when the budget is spent by then, so the cut carries the
/// budget's own code and a `truncated` marker (the same wording both
/// modes use); any other failure keeps the code and message it arrived
/// with — a source that will not decode at t=10 is a backend failure,
/// not a budget one, and must not read as "spend more time".
fn map_budget_err(err: ToolError, budget: &ffmpeg::TimeBudget) -> ToolError {
	// Either the ceiling was already spent when this run was about to
	// start, or the run was killed by the window its remainder handed it
	// — both name the call's wall-clock budget in the message. A decode
	// failure names ffmpeg's exit code instead and keeps its own code.
	let cut = budget.exhausted() || err.message.contains("wall-clock budget");
	if cut {
		ToolError::new(
			CODE_TIME_BUDGET_EXCEEDED,
			format!(
				"analysis.export_thumbnails truncated by the wall-clock budget: {}",
				err.message
			),
		)
		.with_tool("analysis.export_thumbnails")
	} else {
		err
	}
}

fn clear_older_thumbs_beyond(outdir: &Path, keep: usize) {
	let Ok(entries) = fs::read_dir(outdir) else {
		return;
	};
	for entry in entries.filter_map(|e| e.ok()) {
		let path = entry.path();
		let Ok(file_type) = entry.file_type() else {
			continue;
		};
		if !file_type.is_file() {
			continue;
		}
		let Some(index) = path
			.file_name()
			.and_then(|n| n.to_str())
			.and_then(parse_thumb_index)
		else {
			continue;
		};
		if index > keep {
			let _ = fs::remove_file(&path);
		}
	}
}

/// Did this run actually produce `after` at a point whose target was
/// never written by anyone else first?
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

	// Frames are produced in a private staging directory inside the
	// caller's outdir, so a rename onto the final path never crosses a
	// filesystem — and only appear under their real names when this call
	// commits them. The guard removes that directory whatever happens:
	// an early `?` return, a budget truncation, a failure halfway through
	// or a panic all find it still there and sweep it. A user file already
	// sitting at a target name is never pre-deleted, so a call that dies
	// cannot take somebody else's file with it.
	let mut guard = StagingGuard::new(&outdir);
	let mut paths: Vec<String> = Vec::new();
	// `times` mode only: targets whose staged frames wait for a clean
	// end of the loop. Nothing is renamed onto a final name until the
	// whole call has run — a failure or budget cut below returns before
	// the commit, so a file already sitting at a target is never
	// replaced (nor deleted by `Drop`) by a call that did not finish.
	let mut pending: Vec<PathBuf> = Vec::new();
	// Set once the budget cuts this call: the failure that reaches the
	// caller is then reported as a truncation (with the cut's own code
	// and the shared marker) instead of an empty result. Never set for
	// any other failure — a decode error at an ordinary point keeps its
	// own code.
	let mut truncated: Option<String> = None;
	// Set by the loop when its own ceiling check stops the call, before
	// any run was started for the next point: with a ceiling that tight
	// ffmpeg is never even spawned, so the run below cannot classify the
	// failure and the loop's own marker is what reports it.
	let mut spent_before_run = false;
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
			// Frames staged for this call sit in `pending`, not in
			// `paths` (they publish only after the loop): the ceiling
			// must count both, or the `times` guard never fired.
			if paths.len() + pending.len() >= MAX_FRAMES {
				break;
			}
			// Budget gate *before* the next point: an exhausted call
			// stops here — a truncated call reports its cut instead of
			// handing back a partial export, and because `times` frames
			// are only published after a clean loop, nothing at a final
			// name was ever touched by the cut.
			if budget.exhausted() {
				// The cut arrives as an error through `map_budget_err`
				// below, so the loop only stops here; `Drop` sweeps the
				// staging directory (the frames never left it).
				spent_before_run = true;
				break;
			}
			let dest = outdir.join(format!("thumb_{index:04}.jpg"));
			// The frame is written into staging under this call's own
			// name, never straight onto the final path: a point past the
			// end of the source then leaves whatever was already at the
			// target untouched instead of truncating it first, and a
			// stale export of the same index can never pass as this
			// run's output (nothing was written here at all).
			let staged = guard.stage_path(&dest);
			let staged_str = strip_verbatim_prefix(&staged.to_string_lossy()).to_string();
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
					&staged_str,
				],
				"analysis.export_thumbnails",
				ffmpeg::RUN_TIMEOUT,
				Some(budget),
			)
			// Reclassified only when the ceiling is what stopped this
			// run: a decode failure at an ordinary point keeps the
			// backend's code, so the caller is never told to buy more
			// time for a source that will not decode. Either way `?`
			// leaves here and `StagingGuard`'s `Drop` sweeps the
			// staging directory — no final name was written yet.
			.map_err(|err| map_budget_err(err, budget))
			.inspect_err(|err| {
				if err.code == CODE_TIME_BUDGET_EXCEEDED {
					truncated = Some("the wall-clock budget ran out during this run".into());
				}
			})?;
			// Evidence by construction: the staging file was absent when
			// the run started (the target name was never pre-deleted, the
			// staging one is this call's own), so what exists now with
			// bytes in it is this run's output. An absent or 0-byte
			// staging file means the point produced nothing — it is never
			// advertised, and the guard will not carry it anywhere.
			// A staging file that did not exist when the run started
			// (the directory is this call's own) is this run's output as
			// soon as it carries bytes.
			let staged_state = fs::metadata(&staged).ok().map(|meta| {
				let mtime = meta
					.modified()
					.ok()
					.and_then(|t| t.duration_since(std::time::UNIX_EPOCH).ok())
					.map(|d| d.as_millis() as i64)
					.unwrap_or(0);
				(meta.len(), mtime)
			});
			if produced_by_this_run(None, staged_state) {
				// Staged only — published after the loop, see `pending`.
				pending.push(dest);
			} else {
				let _ = fs::remove_file(&staged);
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
		// Product contract: a caller that re-runs an interval export must
		// never be shown a leftover frame from an earlier run — so the
		// sequence is written into staging and the *committed* names are
		// what the collection pass below advertises. Nothing already in
		// the outdir is pre-deleted: a `thumb_NNNN.jpg` this run did not
		// produce (a file from another source, or an index past the end
		// of this clip) keeps its bytes on disk and stays out of the
		// result, which is also why a user file such as
		// `thumb_backup.jpg` — matching no index at all — is never
		// touched.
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
		// The sequence writes into staging, and the staging directory
		// lives inside `outdir` — so committing a frame later is one
		// `rename` on the same filesystem, never a copy across devices.
		// Escape only that directory: a literal `%` there must become
		// `%%` for image2, while the filename's `%04d` counter must stay
		// a single `%` (doubling it turns the sequence pattern into a
		// literal name and every frame collides). No trailing separator
		// either: image2 would treat `//thumb_...` as a name change.
		let staging_part = strip_verbatim_prefix(&guard.dir().to_string_lossy()).to_string();
		let staging_part = staging_part
			.strip_suffix(std::path::MAIN_SEPARATOR)
			.unwrap_or(&staging_part)
			.to_string();
		let staging_escaped = staging_part.replace('%', "%%");
		// The staging file names carry the tool's own `oak_` prefix, so
		// the sequence pattern does too — the collection below strips it
		// again when it applies the strict `thumb_NNNN.jpg` predicate.
		let file_str = format!(
			"{}{}oak_thumb_%04d.jpg",
			staging_escaped,
			std::path::MAIN_SEPARATOR
		);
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

		ffmpeg::run_checked_within(
			&arg_refs,
			"analysis.export_thumbnails",
			ffmpeg::RUN_TIMEOUT,
			Some(budget),
		)
		.map_err(|err| map_budget_err(err, budget))
		.inspect_err(|err| {
			// A run the window killed, or a ceiling already spent when
			// this call got here: report the cut, never an empty result.
			if err.code == CODE_TIME_BUDGET_EXCEEDED && truncated.is_none() {
				truncated = Some("the wall-clock budget ran out during this run".into());
			}
		})?;
		// Collect from *staging*: every file there was written by this
		// run (the directory is created empty for this call), so
		// "produced" needs no before/after comparison — and the directory
		// is only named here, never read into memory as bytes. A file
		// already in the outdir under the same name is left alone until
		// the commit below replaces it in one rename; a user file such as
		// `thumb_backup.jpg` matches no index at all, so it is never
		// collected, committed or removed.
		// Ticks are exclusive of the source's end: a 6.0s clip at 2s
		// yields ticks at 0/2/4 — three files, `thumb_0001.jpg` ..
		// `thumb_0003.jpg` — so the pattern's last index is `ticks`, not
		// `ticks - 1`.
		let pattern_limit = ticks.map(|t| t + 1).unwrap_or(usize::MAX);
		let mut staged: Vec<PathBuf> = fs::read_dir(guard.dir())
			.map_err(|err| {
				ToolError::new(crate::error::CODE_IO, format!("read staging dir: {err}"))
			})?
			.filter_map(|e| e.ok())
			.map(|e| e.path())
			.filter(|p| {
				// Strict, per-file name match on `thumb_NNNN.jpg`, with
				// the staging-only `oak_` prefix stripped first.
				p.file_name()
					.and_then(|n| n.to_str())
					.and_then(|n| n.strip_prefix("oak_"))
					.and_then(parse_thumb_index)
					.is_some_and(|index| index < pattern_limit)
			})
			.collect();
		staged.sort();
		// Defence in depth: the pre-flight (known duration) and the run
		// timeout (unknown duration) both bound this; never advertise
		// more than the ceiling regardless.
		staged.truncate(MAX_FRAMES);
		// Commit: each frame appears under its real name only now, in one
		// rename. The frames are already on disk (the single ffmpeg run
		// above produced them all before the budget could be spent), so
		// committing them does not start any work and does not re-check
		// the budget — a call that ran to its end publishes everything it
		// produced; only the truncation below, which never commits, can
		// leave the outdir untouched.
		for path in &staged {
			let staged_name = path.file_name().expect("a staged file has a name");
			// The staging file carries the tool's own `oak_` prefix; the
			// published name is the plain `thumb_NNNN.jpg` the caller
			// expects, so strip it before renaming.
			let final_name = staged_name
				.to_str()
				.and_then(|n| n.strip_prefix("oak_"))
				.map(std::ffi::OsString::from)
				.unwrap_or_else(|| staged_name.to_os_string());
			let dest = outdir.join(final_name);
			paths.push(guard.commit(&dest)?);
		}
		// The shared cleanup below runs only after every failure return:
		// this branch commits and falls through, so a truncated or
		// failed call never reaches it and the old frames stay put.
	}

	// A call the ceiling stopped never advertised anything: report the
	// cut with its own code and the shared marker instead of an empty
	// result. This branch is only reachable from the `times` budget
	// gate (the run paths return on their own), and no `times` frame
	// was published before it — `Drop` sweeps staging, the previous
	// export stays untouched below this point.
	if spent_before_run && truncated.is_none() {
		truncated = Some("the wall-clock budget was spent before the next point".into());
	}
	if let Some(reason) = truncated.take() {
		paths.clear();
		return Err(ToolError::new(
			CODE_TIME_BUDGET_EXCEEDED,
			format!("analysis.export_thumbnails truncated by the wall-clock budget: {reason}"),
		)
		.with_tool("analysis.export_thumbnails"));
	}
	// `times` mode publishes only now: the whole loop above ran
	// cleanly (no failure, no budget cut — those returned before this
	// point, with nothing renamed). A pre-existing file at a target is
	// replaced by *this successful call* on purpose (a re-export of
	// the same points), never by one that failed.
	for dest in &pending {
		paths.push(guard.commit(dest)?);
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
	// The cleanup runs **here** — after every failure return — and only
	// for `interval_sec`: that mode owns the whole `thumb_NNNN.jpg`
	// namespace (its sequence pattern writes every index), so a leftover
	// from an earlier, *longer* export must not survive it — the caller
	// would be shown a frame this run did not produce. `times` mode
	// picks its points explicitly and sweeps nothing: an existing
	// `thumb_NNNN.jpg` at another index is the user's file, not this
	// call's residue (re-review 12-15 #2). A call that failed or was cut
	// short never reaches this line at all: its own frames go with `Drop`
	// and everything the last run left stays exactly as it was. Keeping
	// by the largest index this run produced — not by how many frames it
	// produced — is what makes a non-consecutive export safe: a run that
	// produced 0 and 5 only keeps `thumb_0005.jpg` instead of sweeping
	// it as the second of two frames. The predicate is a strict
	// per-file name match (`thumb_` + four ASCII digits + `.jpg`, single
	// level, no recursion, regular files only), so a name such as
	// `thumb_backup.jpg` matches no index and is left alone.
	if paths.is_empty() {
		return Err(ffmpeg::no_markers(
			"analysis.export_thumbnails",
			"ffmpeg produced no thumbnails for the requested interval",
		));
	}
	if parsed.times.is_none() {
		clear_residual_beyond_last_produced(&outdir, &paths);
	}
	// The call ran to a successful end: every advertised frame stays.
	guard.finished = true;
	Ok(json!({ "paths": paths, "count": paths.len() }))
}

/// #4 (error codes): a run that fails for its *own* reason keeps the
/// backend's code, never the budget's — a caller that reads
/// `ANALYSIS_TIME_BUDGET_EXCEEDED` would buy more time for a source
/// that will not decode. The guard is the `map_budget_err` predicate
/// itself: a failure message that names the call's wall-clock budget
/// *is* a cut, anything else is not.
#[test]
fn only_a_budget_stopped_run_carries_the_budget_code() {
	let spent = ffmpeg::TimeBudget::with_total(Some(std::time::Duration::ZERO));
	let backend = ToolError::new(
		crate::error::CODE_BACKEND,
		"ffmpeg failed with exit code 1 for 'analysis.export_thumbnails': Invalid argument",
	);
	let reclassified = map_budget_err(backend, &spent);
	assert_eq!(
		reclassified.code, CODE_TIME_BUDGET_EXCEEDED,
		"a ceiling already spent must read as the cut: {reclassified}"
	);
	assert!(
		reclassified.message.contains("truncated"),
		"both modes share the marker: {}",
		reclassified.message
	);
	let decode = ToolError::new(
		crate::error::CODE_BACKEND,
		"ffmpeg failed with exit code 1 for 'analysis.export_thumbnails': Error while \
		 decoding stream #0:0: Invalid data found when processing input",
	);
	let kept = map_budget_err(decode, &ffmpeg::TimeBudget::start());
	assert_eq!(
		kept.code,
		crate::error::CODE_BACKEND,
		"a decode failure keeps the backend code: {kept}"
	);
	let killed = ToolError::new(
		crate::error::CODE_BACKEND,
		"ffmpeg was killed: the call's wall-clock budget of 1ms ran out mid-run",
	);
	let cut = map_budget_err(killed, &ffmpeg::TimeBudget::start());
	assert_eq!(
		cut.code, CODE_TIME_BUDGET_EXCEEDED,
		"a run the window killed is a cut too: {cut}"
	);
}

/// The Drop contract, in both halves: a guard that never finished
/// removes what it published when it goes (an early `?` return, a
/// panic — every exit but success), and a guard marked finished keeps
/// the frames the successful call advertised. This is the *whole*
/// mechanism: the production sweep lives in `StagingGuard::drop`, so
/// deleting it makes this test fail.
#[test]
fn staging_guard_sweeps_published_frames_unless_finished() {
	let outdir = std::env::temp_dir().join(format!("unit_guarddrop_{}", std::process::id()));
	let _ = fs::remove_dir_all(&outdir);
	fs::create_dir_all(&outdir).expect("outdir");
	{
		let mut guard = StagingGuard::new(&outdir);
		let dest = outdir.join("thumb_0001.jpg");
		fs::write(guard.stage_path(&dest), b"frame bytes").expect("stage");
		guard.commit(&dest).expect("publish");
		assert!(dest.is_file(), "published before the early return");
		// The early-return path: `guard` drops here with `finished`
		// still clear, and the published frame must go with it.
	}
	assert!(
		!outdir.join("thumb_0001.jpg").exists(),
		"Drop must sweep the frames of a call that never finished"
	);
	{
		let mut guard = StagingGuard::new(&outdir);
		let dest = outdir.join("thumb_0002.jpg");
		fs::write(guard.stage_path(&dest), b"frame bytes").expect("stage");
		guard.commit(&dest).expect("publish");
		guard.finished = true;
	}
	assert!(
		outdir.join("thumb_0002.jpg").is_file(),
		"a finished call keeps the frames it advertised"
	);
	let _ = fs::remove_dir_all(&outdir);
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
	/// P3-2: a truncated probe stream names the real cause instead of
	/// letting the parse blame the file.
	#[test]
	fn truncated_probe_names_the_real_cause() {
		let err = truncated_probe("clip.mp4");
		assert_eq!(err.code, crate::error::CODE_BACKEND);
		assert!(
			err.message.contains("truncated") && err.message.contains("clip.mp4"),
			"{}",
			err.message
		);
	}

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
		// A system sensitive root is refused outright. The root is taken
		// from the platform's own list instead of a hard-coded Unix path,
		// so the same assertion holds on Windows (`C:\\Windows`) without
		// ever depending on a path that only exists on one OS.
		#[cfg(windows)]
		let root = PathBuf::from("C:\\Windows");
		#[cfg(not(windows))]
		let root = PathBuf::from(SENSITIVE_ROOTS[0]);
		let err = with_budget(
			&export_args(&src, &root, None),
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
			!root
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
		#[cfg(windows)]
		let root = PathBuf::from("C:\\Windows");
		#[cfg(not(windows))]
		let root = PathBuf::from(SENSITIVE_ROOTS[0]);
		#[cfg(unix)]
		std::os::unix::fs::symlink(&root, &link).expect("create the symlink");
		let err = resolve_outdir(&link.display().to_string())
			.expect_err("a symlink into a sensitive root must be refused");
		assert_eq!(err.code, CODE_OUTDIR_NOT_ALLOWED, "got: {err}");
		let root_name = root.display().to_string();
		assert!(
			err.message.contains(&root_name),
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

	/// #4 (re-review 12-15 #2, data loss): a `times` export picks its
	/// points explicitly, so it sweeps **nothing** — six points first,
	/// then three, and `thumb_0003.jpg` .. `thumb_0005.jpg` of the
	/// earlier export stay on disk (they are the user's files, not this
	/// call's residue) while the three re-exported frames and an
	/// unrelated `thumb_backup.jpg` are there too. The namespace sweep
	/// belongs to `interval_sec` alone — see
	/// `interval_clears_the_thumb_namespace_but_spares_user_files`.
	#[test]
	fn times_export_keeps_the_frames_of_a_longer_previous_export() {
		let Some(()) = ffmpeg_or_skip("times_export_keeps_the_frames_of_a_longer_previous_export")
		else {
			return;
		};
		let src = make_clip("times_sweep");
		let outdir = std::env::temp_dir().join(format!("unit_tsweep_{}", std::process::id()));
		let _ = fs::remove_dir_all(&outdir);
		fs::create_dir_all(&outdir).expect("outdir");
		let first = json!([0, 1, 2, 3, 4, 5]);
		with_budget(
			&export_args(
				&src,
				&outdir,
				Some(first.as_array().cloned().expect("times array")),
			),
			&ffmpeg::TimeBudget::start(),
		)
		.expect("six-point export");
		for i in 0..6 {
			assert!(
				outdir.join(format!("thumb_{i:04}.jpg")).is_file(),
				"the six-point export must have produced thumb_{i:04}.jpg"
			);
		}
		let user_file = outdir.join("thumb_backup.jpg");
		fs::write(&user_file, b"user file").expect("user file");
		let second = json!([0, 1, 2]);
		with_budget(
			&export_args(
				&src,
				&outdir,
				Some(second.as_array().cloned().expect("times array")),
			),
			&ffmpeg::TimeBudget::start(),
		)
		.expect("three-point export");
		for i in 0..3 {
			assert!(
				outdir.join(format!("thumb_{i:04}.jpg")).is_file(),
				"a frame of this run must survive: thumb_{i:04}.jpg"
			);
		}
		for i in 3..6 {
			assert!(
				outdir.join(format!("thumb_{i:04}.jpg")).is_file(),
				"times mode must not sweep the earlier export's thumb_{i:04}.jpg"
			);
		}
		assert!(
			user_file.is_file(),
			"a name that matches no index is never touched"
		);
		let _ = fs::remove_dir_all(&outdir);
	}

	/// The previous export must survive a call the budget cuts **in the
	/// middle**: six frames from the last run, then a times export whose
	/// ceiling is spent before it can publish anything. The failure may
	/// not take `thumb_0003.jpg` .. `thumb_0006.jpg` with it — the
	/// cleanup runs only after every failure return, and this call's own
	/// frames (there are none) are what `Drop` would sweep.
	#[test]
	fn times_budget_failure_keeps_the_previous_six_frames() {
		let Some(()) = ffmpeg_or_skip("times_budget_failure_keeps_the_previous_six_frames") else {
			return;
		};
		let src = make_clip("prev_kept");
		let outdir = std::env::temp_dir().join(format!("unit_prevkept_{}", std::process::id()));
		let _ = fs::remove_dir_all(&outdir);
		fs::create_dir_all(&outdir).expect("outdir");
		let first = json!([0, 1, 2, 3, 4, 5]);
		with_budget(
			&export_args(
				&src,
				&outdir,
				Some(first.as_array().cloned().expect("times array")),
			),
			&ffmpeg::TimeBudget::start(),
		)
		.expect("six-point export");
		for i in 0..6 {
			assert!(
				outdir.join(format!("thumb_{i:04}.jpg")).is_file(),
				"the six-point export must have produced thumb_{i:04}.jpg"
			);
		}
		// The next call never gets to publish: its ceiling is already
		// spent when the first point is about to run.
		let second = json!([0, 1, 2, 3, 4, 5]);
		let err = with_budget(
			&export_args(
				&src,
				&outdir,
				Some(second.as_array().cloned().expect("times array")),
			),
			&ffmpeg::TimeBudget::with_total(Some(std::time::Duration::from_millis(1))),
		)
		.expect_err("a spent ceiling must fail the call");
		assert!(
			matches!(
				err.code.as_str(),
				CODE_TIME_BUDGET_EXCEEDED | crate::error::CODE_BACKEND
			),
			"the failure must carry a structured code: {err}"
		);
		for i in 0..6 {
			assert!(
				outdir.join(format!("thumb_{i:04}.jpg")).is_file(),
				"a failed call must leave the previous export alone: thumb_{i:04}.jpg"
			);
		}
		let _ = fs::remove_dir_all(&outdir);
	}

	/// The forward-slash UNC spellings Windows parses as UNC/device
	/// prefixes (rust-lang/rust#154164) are refused by the outdir
	/// guard too — `//server/share` used to sail past the
	/// backslash-only check and write over SMB with zero confirmation.
	/// The mixed first-separator twins `\/server` and `/\server`
	/// (Windows normalises them to a double separator, i.e. UNC) are
	/// in the same family, as are the device namespaces `\\.\…` and
	/// `\\?\…` (non-drive) — recognised before the strip can remove
	/// the marker (review P2). The verbatim drive form `//?/C:/…`
	/// folds to a local path and is not refused as UNC.
	#[test]
	fn outdir_policy_refuses_forward_slash_unc_spellings() {
		for bad in [
			"//server/share/out",
			"//?/UNC/server/share/out",
			"//./device/out",
			r"\/server/share/out",
			r"/\server/share/out",
			r"\\.\device\out",
			r"\\?\device\out",
		] {
			let err = check_outdir_policy(bad, Path::new(bad))
				.expect_err("forward-slash UNC/device must be refused");
			assert_eq!(err.code, CODE_OUTDIR_NOT_ALLOWED, "got: {err}");
		}
	}

	/// [Re-review round 2 P0] The UNC refusal must land before the
	/// resolution touches the filesystem at all: on Windows the very
	/// first `exists()` on `//server/share/out` hits the share (SMB
	/// fetch, NTLM hash out). The probe flag makes the ordering a
	/// runtime fact — a refusal with `FS_PROBED` still clear proves no
	/// `exists()` ever ran, for every slash form.
	#[test]
	fn resolve_outdir_refuses_unc_before_touching_the_filesystem() {
		for bad in [
			"//server/share/out",
			r"\\server\share\out",
			r"\/server/share/out",
			r"/\server/share/out",
			"//?/UNC/server/share/out",
			// Both device spellings — review P2: `\\.\device` used to
			// pass because the strip removed the marker first, while
			// `//./device` was refused after the fold.
			r"\\.\device\out",
			r"\\?\device\out",
			"//./device/out",
		] {
			FS_PROBED.with(|flag| flag.set(false));
			let err = resolve_outdir(bad).expect_err("a UNC outdir must be refused by spelling");
			assert_eq!(err.code, CODE_OUTDIR_NOT_ALLOWED, "got: {err}");
			assert!(
				err.message.contains("UNC/device"),
				"the spelling rule must name itself: {err}"
			);
			assert!(
				!FS_PROBED.with(|flag| flag.get()),
				"refusal for {bad} must precede the first exists() — no filesystem touch"
			);
		}
		// Controls: the verbatim *drive* form and a plain local path
		// are not UNC — neither may be eaten by the spelling rule.
		FS_PROBED.with(|flag| flag.set(false));
		let err = resolve_outdir(r"\\?\C:\clips\out")
			.expect_err("no such directory on this platform either");
		assert!(
			!err.message.contains("UNC/device"),
			"the verbatim drive form is local, not UNC: {err}"
		);
		resolve_outdir("/nonexistent-oak-round3/out")
			.expect("a local absolute path must never be refused as UNC/device");
	}

	/// [Data loss] A target that held a file *before* this call is
	/// never deleted by the failure that follows: `Drop` sweeps only
	/// the frames this call created. The prior bytes are replaced by a
	/// successful commit (a re-export), but a call that then fails must
	/// leave a file on disk — pre-fix the guard removed it and the
	/// user's prior export was simply gone (re-review 12-15 #2).
	#[test]
	fn a_dropped_guard_keeps_a_preexisting_target() {
		let outdir = std::env::temp_dir().join(format!("unit_guard_{}", std::process::id()));
		let _ = fs::remove_dir_all(&outdir);
		fs::create_dir_all(&outdir).expect("outdir");
		let dest = outdir.join("thumb_0000.jpg");
		fs::write(&dest, b"the user's prior frame").expect("prior frame");
		{
			let mut guard = StagingGuard::new(&outdir);
			let staged = guard.stage_path(&dest);
			fs::write(&staged, b"this call's frame").expect("staged frame");
			guard.commit(&dest).expect("the commit itself succeeds");
			// `finished` stays clear: the call fails after this point,
			// and `Drop` runs over what was published.
		}
		assert!(
			dest.is_file(),
			"a failed call must not delete the file that was there before"
		);
		assert_eq!(
			fs::read(&dest)
				.expect("the file must be readable")
				.as_slice(),
			b"the user's prior frame".as_slice(),
			"and its original bytes must be restored, not this call's frame"
		);
		let _ = fs::remove_dir_all(&outdir);
	}

	/// [Review P3②] Double-fault corner: when the restore itself
	/// fails, the staging directory holds the only surviving copy of
	/// the user's prior bytes — `Drop` must keep it for manual
	/// recovery instead of `remove_dir_all` deleting the backup one
	/// line later. A clean exit still discards staging.
	#[test]
	fn a_failed_restore_keeps_the_backup_directory() {
		let outdir = std::env::temp_dir().join(format!("unit_restore_{}", std::process::id()));
		let _ = fs::remove_dir_all(&outdir);
		fs::create_dir_all(&outdir).expect("outdir");
		let dest = outdir.join("thumb_0000.jpg");
		fs::write(&dest, b"the user's prior frame").expect("prior frame");
		let mut guard = StagingGuard::new(&outdir);
		let staged = guard.stage_path(&dest);
		fs::write(&staged, b"this call's frame").expect("staged frame");
		guard.commit(&dest).expect("the commit itself succeeds");
		let staging_dir = guard.dir.clone();
		// Break the backup so the restore in `Drop` cannot succeed —
		// the second half of the double fault.
		fs::remove_file(staging_dir.join("bak_thumb_0000.jpg")).expect("backup removed");
		drop(guard);
		assert!(
			staging_dir.exists(),
			"a failed restore must keep the staging directory — deleting it would lose the only copy"
		);
		// Clean exit: `finished` set, nothing to restore, staging goes.
		let mut clean = StagingGuard::new(&outdir);
		let second = outdir.join("thumb_0001.jpg");
		let staged = clean.stage_path(&second);
		fs::write(&staged, b"frame").expect("staged");
		clean.commit(&second).expect("commit");
		let clean_dir = clean.dir.clone();
		clean.finished = true;
		drop(clean);
		assert!(!clean_dir.exists(), "a clean guard still discards staging");
		assert!(second.is_file(), "the published file survives a clean exit");
		let _ = fs::remove_dir_all(&staging_dir);
		let _ = fs::remove_dir_all(&outdir);
	}

	/// [Data loss] A `times` export stages every frame first and only
	/// publishes after the whole loop ran cleanly: when a commit then
	/// fails mid-way (here the second target is a directory the backup
	/// copy cannot read), the first target — which the publish had
	/// already replaced — must keep its **original bytes**: `Drop`
	/// restores the backup, so a failed call leaves the prior file's
	/// content intact, not this run's frame (re-review P2b:
	/// content-level, not just a file-shaped shell).
	#[test]
	fn a_failed_times_commit_keeps_the_prior_file_at_an_earlier_target() {
		let Some(()) =
			ffmpeg_or_skip("a_failed_times_commit_keeps_the_prior_file_at_an_earlier_target")
		else {
			return;
		};
		let src = make_clip("times_commit_fail");
		let outdir = std::env::temp_dir().join(format!("unit_tfail_{}", std::process::id()));
		let _ = fs::remove_dir_all(&outdir);
		fs::create_dir_all(&outdir).expect("outdir");
		let prior = outdir.join("thumb_0000.jpg");
		let prior_bytes = b"the user's prior frame";
		fs::write(&prior, prior_bytes).expect("prior frame");
		// A directory at the second target: the backup copy cannot
		// read it, so the commit fails after the first frame was
		// published — and that publish must roll back byte-exact.
		fs::create_dir(outdir.join("thumb_0001.jpg")).expect("blocking dir");
		let times = json!([0, 1]);
		let err = match with_budget(
			&export_args(
				&src,
				&outdir,
				Some(times.as_array().cloned().expect("times array")),
			),
			&ffmpeg::TimeBudget::start(),
		) {
			Err(err) => err,
			Ok(out) => panic!("the second commit must fail, not return {out}"),
		};
		assert_eq!(err.code, crate::error::CODE_IO, "got: {err}");
		assert!(
			prior.is_file(),
			"the prior file at the earlier target must survive the failed call"
		);
		assert_eq!(
			fs::read(&prior)
				.expect("the prior file must be readable")
				.as_slice(),
			prior_bytes.as_slice(),
			"the prior file must keep its original bytes — the failed call's frame must not remain"
		);
		let _ = fs::remove_dir_all(&outdir);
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

	/// A pre-seeded `thumb_9999.jpg` must not survive an interval export
	/// that rewrites the whole `thumb_NNNN.jpg` namespace — the caller
	/// would otherwise be shown a frame this run did not produce — while
	/// a user file that matches no index keeps its bytes.
	#[test]
	fn interval_clears_the_thumb_namespace_but_spares_user_files() {
		let Some(()) = ffmpeg_or_skip("interval_clears_the_thumb_namespace_but_spares_user_files")
		else {
			return;
		};
		let src = make_clip("stale_interval");
		let outdir = std::env::temp_dir().join(format!("unit_ns_{}", std::process::id()));
		let _ = fs::remove_dir_all(&outdir);
		fs::create_dir_all(&outdir).expect("outdir");
		let stale = outdir.join("thumb_9999.jpg");
		fs::write(&stale, b"stale export from an earlier call").expect("stale file");
		let user_file = outdir.join("thumb_backup.jpg");
		fs::write(&user_file, b"user's own backup, not this tool's output").expect("user file");
		let out = with_budget(
			&export_args(&src, &outdir, None),
			&ffmpeg::TimeBudget::start(),
		)
		.expect("export into the outdir");
		let paths = out["paths"].as_array().expect("paths array");
		assert!(!paths.is_empty(), "expected thumbnails, got {out}");
		assert!(
			!stale.exists(),
			"the stale export must be cleared before the run, not counted"
		);
		assert!(
			user_file.exists(),
			"thumb_backup.jpg is the user's file and must survive the cleanup"
		);
		let _ = fs::remove_dir_all(&outdir);
	}

	/// No frame reaches the caller's outdir before this call commits it:
	/// the target is untouched while the run is still producing, and a
	/// run that dies leaves neither a thumbnail nor a staging directory
	/// behind (the guard sweeps it on the way out).
	/// Success path: after this run committed its three frames, the stale
	/// `thumb_9999.jpg` from an earlier export is gone and this run's own
	/// frames are on disk — the cleanup happens *after* the commit, never
	/// before it.
	#[test]
	fn stale_thumb_is_cleared_only_after_a_successful_interval_commit() {
		let Some(()) =
			ffmpeg_or_skip("stale_thumb_is_cleared_only_after_a_successful_interval_commit")
		else {
			return;
		};
		let src = make_clip("stale_after");
		let outdir = std::env::temp_dir().join(format!("unit_after_{}", std::process::id()));
		let _ = fs::remove_dir_all(&outdir);
		fs::create_dir_all(&outdir).expect("outdir");
		let stale = outdir.join("thumb_9999.jpg");
		fs::write(&stale, b"stale export from an earlier call").expect("stale file");
		let out = with_budget(
			&export_args(&src, &outdir, None),
			&ffmpeg::TimeBudget::with_total(Some(std::time::Duration::from_secs(120))),
		)
		.expect("a successful interval export");
		assert!(out["count"].as_u64().unwrap_or(0) >= 1, "got: {out}");
		assert!(
			!stale.exists(),
			"the stale thumb_9999.jpg must be cleared after the successful commit"
		);
		for path in out["paths"].as_array().expect("paths array") {
			let name = Path::new(path.as_str().expect("utf8 path")).to_path_buf();
			assert!(
				name.is_file(),
				"this run's frames must be on disk: {name:?}"
			);
			let index = name
				.file_name()
				.and_then(|n| n.to_str())
				.and_then(parse_thumb_index)
				.expect("thumb index");
			assert!(
				(1..=3).contains(&index),
				"expected one of this run's three early frames, got {index}"
			);
		}
		let _ = fs::remove_dir_all(&outdir);
	}

	/// Failure path: a call the budget truncated must leave the previous
	/// export's frames exactly as they were — the cleanup only ever runs
	/// on the success path, so a failed call never destroys old frames.
	#[test]
	fn truncated_interval_keeps_the_previous_frames() {
		let Some(()) = ffmpeg_or_skip("truncated_interval_keeps_the_previous_frames") else {
			return;
		};
		let src = make_clip("stale_trunc");
		let outdir = std::env::temp_dir().join(format!("unit_trunc_{}", std::process::id()));
		let _ = fs::remove_dir_all(&outdir);
		fs::create_dir_all(&outdir).expect("outdir");
		let stale = outdir.join("thumb_9999.jpg");
		fs::write(&stale, b"stale export from an earlier call").expect("stale file");
		let err = with_budget(
			&export_args(&src, &outdir, None),
			&ffmpeg::TimeBudget::with_total(Some(std::time::Duration::from_millis(1))),
		)
		.expect_err("an exhausted budget must truncate the call");
		// The ceiling is spent before ffmpeg can even spawn, so the run
		// itself refuses with the backend's budget message — either way
		// the call fails without committing, which is what this test is
		// about: the previous frames must survive.
		assert!(
			matches!(
				err.code.as_str(),
				CODE_TIME_BUDGET_EXCEEDED | crate::error::CODE_BACKEND
			),
			"a spent budget must stop the call with its own code: {err}"
		);
		assert!(
			stale.exists(),
			"a truncated call must leave the previous frames untouched"
		);
		let _ = fs::remove_dir_all(&outdir);
	}

	#[test]
	fn frames_are_staged_and_only_appear_when_committed() {
		let Some(()) = ffmpeg_or_skip("frames_are_staged_and_only_appear_when_committed") else {
			return;
		};
		let src = make_clip("staging");
		let outdir = std::env::temp_dir().join(format!("unit_stage_{}", std::process::id()));
		let _ = fs::remove_dir_all(&outdir);
		fs::create_dir_all(&outdir).expect("outdir");
		// Through the real call first: the frames it advertises are on
		// disk, and the staging directory it used is not.
		let out = with_budget(
			&export_args(&src, &outdir, None),
			&ffmpeg::TimeBudget::start(),
		)
		.expect("export into the outdir");
		assert!(
			out["count"].as_u64().unwrap_or(0) >= 1,
			"the call must produce frames: {out}"
		);
		// The guard is what creates staging and what cleans it up: after
		// a successful call neither may remain.
		{
			let mut guard = StagingGuard::new(&outdir);
			let dest = outdir.join("thumb_0000.jpg");
			let staged = guard.stage_path(&dest);
			assert!(
				staged.starts_with(guard.dir()),
				"staging must live inside the guard's directory: {staged:?}"
			);
			fs::write(&staged, b"frame bytes").expect("staged file");
			assert!(
				!dest.exists(),
				"a staged frame must not be visible at its final name yet"
			);
			guard.commit(&dest).expect("commit");
			// Marked finished *inside* the scope: a committed frame is
			// part of the result only once the call says so, and a guard
			// that drops unfinished takes its published frames with it
			// (the contract `staging_guard_sweeps_published_frames_unless
			// _finished` pins down).
			guard.finished = true;
		}
		let dest = outdir.join("thumb_0000.jpg");
		assert!(dest.is_file(), "the committed frame must exist: {dest:?}");
		// The staging directory itself is gone with the guard.
		let leftover_staging: Vec<String> = fs::read_dir(&outdir)
			.expect("read outdir")
			.filter_map(|e| e.ok())
			.filter_map(|e| e.file_name().to_str().map(str::to_string))
			.filter(|name| name.starts_with(".oak-staging"))
			.collect();
		assert!(
			leftover_staging.is_empty(),
			"staging must not survive the call: {leftover_staging:?}"
		);
		// A frame produced but never committed stays invisible and is
		// swept with the guard. The second block uses a fresh directory
		// so this run's own committed `thumb_0000.jpg` cannot be mistaken
		// for the uncommitted one under test.
		let outdir2 = std::env::temp_dir().join(format!("unit_stage2_{}", std::process::id()));
		let _ = fs::remove_dir_all(&outdir2);
		fs::create_dir_all(&outdir2).expect("outdir2");
		{
			let guard = StagingGuard::new(&outdir2);
			fs::write(
				guard.stage_path(&outdir2.join("thumb_0001.jpg")),
				b"never committed",
			)
			.expect("staged file");
			assert!(
				!outdir2.join("thumb_0001.jpg").exists(),
				"an uncommitted frame must never reach the outdir"
			);
		}
		assert!(
			!outdir2.join("thumb_0001.jpg").exists(),
			"the guard must remove uncommitted frames"
		);
		let _ = fs::remove_dir_all(&outdir2);
		let _ = fs::remove_dir_all(&outdir);
	}

	/// The comparison used to decide "did this run produce it?" never
	/// reads a whole file into memory: it compares sizes first and only
	/// touches the bytes when the sizes already match, in fixed 64 KiB
	/// windows. A >1 MiB pair of equal-size files is decided without ever
	/// holding more than one window.
	#[test]
	fn changed_files_are_compared_in_chunks_not_whole_file() {
		use std::io::{Seek, Write};
		let dir = std::env::temp_dir().join(format!("unit_chunk_{}", std::process::id()));
		let _ = fs::remove_dir_all(&dir);
		fs::create_dir_all(&dir).expect("dir");
		let big = dir.join("big.bin");
		let mut chunk = vec![0u8; 64 * 1024];
		chunk.fill(7);
		{
			let mut file = fs::File::create(&big).expect("create");
			for _ in 0..17 {
				file.write_all(&chunk).expect("write chunk");
			}
		}
		let size = fs::metadata(&big).expect("metadata").len();
		assert!(size > 1024 * 1024, "the fixture must exceed 1 MiB: {size}");
		let twin = dir.join("twin.bin");
		fs::copy(&big, &twin).expect("copy");
		assert!(
			!files_differ_in_chunks(&big, &twin).unwrap_or(true),
			"identical files must compare equal"
		);
		// Same size, different bytes: only the differing window decides.
		let bytes = fs::read(&twin).expect("read twin");
		let mut tail = fs::OpenOptions::new()
			.write(true)
			.open(&twin)
			.expect("open");
		tail.seek(std::io::SeekFrom::End(-1)).expect("seek");
		let last = *bytes.last().expect("non-empty");
		tail.write_all(&[last ^ 0xFF]).expect("flip byte");
		drop(tail);
		assert!(
			files_differ_in_chunks(&big, &twin).expect("both readable"),
			"a single flipped byte must be found"
		);
		let _ = fs::remove_dir_all(&dir);
	}

	/// Two guards over the **same** outdir must never share a directory:
	/// a shared name would let one guard's `Drop` sweep away the other's
	/// frames mid-write (the pid-only name this replaced did exactly that
	/// for two concurrent exports inside one process).
	#[test]
	fn staging_directories_are_unique_per_call() {
		let outdir = std::env::temp_dir().join(format!("unit_stageuniq_{}", std::process::id()));
		let _ = fs::remove_dir_all(&outdir);
		fs::create_dir_all(&outdir).expect("outdir");
		{
			let first = StagingGuard::new(&outdir);
			let second = StagingGuard::new(&outdir);
			assert_ne!(
				first.dir(),
				second.dir(),
				"two guards over one outdir must stage apart: {:?} vs {:?}",
				first.dir(),
				second.dir()
			);
			// Both directories really exist at the same time — one did not
			// delete the other's.
			assert!(first.dir().is_dir(), "first staging dir must exist");
			assert!(second.dir().is_dir(), "second staging dir must exist");
		}
		// The guards are gone with their scopes; nothing is left behind.
		let leftovers: Vec<String> = fs::read_dir(&outdir)
			.expect("read outdir")
			.filter_map(|e| e.ok())
			.filter_map(|e| e.file_name().to_str().map(str::to_string))
			.filter(|name| name.starts_with(".oak-staging"))
			.collect();
		assert!(
			leftovers.is_empty(),
			"staging must not survive the guards: {leftovers:?}"
		);
		let _ = fs::remove_dir_all(&outdir);
	}

	/// Non-consecutive interval output must be kept by the **largest index
	/// this run produced**, not by how many frames it produced: two frames
	/// at `thumb_0000.jpg` and `thumb_0009.jpg` have `paths.len() == 2`,
	/// and a count-based keep would delete the frame that was just
	/// committed.
	#[test]
	fn interval_cleanup_keeps_the_largest_produced_index() {
		let outdir = std::env::temp_dir().join(format!("unit_maxidx_{}", std::process::id()));
		let _ = fs::remove_dir_all(&outdir);
		fs::create_dir_all(&outdir).expect("outdir");
		let frame = |n: usize| outdir.join(format!("thumb_{n:04}.jpg"));
		fs::write(frame(0), b"produced now").expect("frame 0");
		fs::write(frame(9), b"produced now").expect("frame 9");
		// Only this run's own namespace is rewritten: a user file that
		// matches no index at all is left alone.
		let user_file = outdir.join("thumb_backup.jpg");
		fs::write(&user_file, b"user file").expect("user file");
		// What the production code computes from `paths`.
		let paths: Vec<String> = vec![
			frame(0).display().to_string(),
			frame(9).display().to_string(),
		];
		let max_produced = paths
			.iter()
			.filter_map(|p| {
				Path::new(p)
					.file_name()
					.and_then(|n| n.to_str())
					.and_then(parse_thumb_index)
			})
			.max();
		assert_eq!(max_produced, Some(9), "the keep bound is the largest index");
		clear_older_thumbs_beyond(&outdir, max_produced.expect("at least one frame"));
		assert!(
			frame(0).is_file(),
			"a produced frame at a lower index must survive"
		);
		assert!(
			frame(9).is_file(),
			"the frame just committed must survive the cleanup"
		);
		assert!(
			user_file.is_file(),
			"a name that matches no index is never touched"
		);
		// A frame past this run's largest index is the leftover the
		// cleanup exists for.
		let older = frame(12);
		fs::write(&older, b"leftover from an earlier run").expect("older frame");
		clear_older_thumbs_beyond(&outdir, max_produced.expect("at least one frame"));
		assert!(
			!older.exists(),
			"a frame past the largest produced index must be swept"
		);
		let _ = fs::remove_dir_all(&outdir);
	}

	/// #3 (macOS): the policy compares the *canonicalised* outdir, but
	/// `SENSITIVE_ROOTS` is spelled the way the system names its
	/// directories — on macOS `/etc` is `/private/etc`, `/var/lib` is
	/// `/private/var/lib`. Matching only the literal spelling would let
	/// an export into a protected root through, so every root is
	/// canonicalised once and both spellings are matched. A machine
	/// without `/private` (plain Linux) cannot exercise the symlink half
	/// and skips it with a note; the literal half runs everywhere.
	#[test]
	fn canonical_and_literal_root_spellings_are_both_refused() {
		// Literal spelling, on the resolved path — every machine.
		let literal = if cfg!(windows) {
			SENSITIVE_ROOTS
				.iter()
				.next()
				.expect("at least one root")
				.to_string()
		} else {
			"/etc".to_string()
		};
		let err = check_outdir_policy(&literal, Path::new(&literal))
			.expect_err("a protected root must be refused on its literal spelling");
		assert_eq!(err.code, CODE_OUTDIR_NOT_ALLOWED, "got: {err}");
		// The macOS half: `/etc` arrives canonicalised as `/private/etc`,
		// and the literal root spelling must still catch it.
		#[cfg(not(windows))]
		{
			let canonical_etc = Path::new("/etc")
				.canonicalize()
				.expect("the system must have an /etc");
			let canonical_str = canonical_etc.to_string_lossy().into_owned();
			if !canonical_str.starts_with("/private") {
				eprintln!(
					"SKIP macOS spelling: this machine's /etc is {canonical_str}, not under /private"
				);
				return;
			}
			let err = check_outdir_policy(&canonical_str, &canonical_etc)
				.expect_err("a canonicalised protected root must still be refused");
			assert_eq!(err.code, CODE_OUTDIR_NOT_ALLOWED, "got: {err}");
			// …and a path *inside* the canonicalised root too.
			let inside = canonical_etc.join("oak-policy-probe");
			let err = check_outdir_policy(&inside.to_string_lossy(), &inside)
				.expect_err("a path inside a canonicalised protected root must be refused");
			assert_eq!(err.code, CODE_OUTDIR_NOT_ALLOWED, "got: {err}");
		}
	}

	/// A Windows verbatim prefix is a spelling of the very same path, so
	/// it is judged by the same rules: `\\?\` + a protected root is
	/// refused exactly like its plain twin. Linux has no verbatim paths —
	/// the prefix there is an ordinary (non-existent) directory name, so
	/// the assertion is Windows-only and skipped here on purpose.
	#[test]
	fn verbatim_prefixed_sensitive_root_is_refused() {
		#[cfg(not(windows))]
		{
			eprintln!(concat!(
				"SKIP verbatim_prefixed_sensitive_root_is_refused: ",
				"`\\?\\` is a Windows-only spelling; on Unix it is an ",
				"ordinary (non-existent) directory name that no policy rule ",
				"matches, so the refusal branch cannot be reached here"
			));
		}
		#[cfg(windows)]
		{
			let plain = check_outdir_policy(r"C:\Windows", Path::new(r"C:\Windows"));
			assert!(plain.is_err(), "the plain spelling must be refused");
			// Raw strings: `"\\?\\C:\\Windows"` decodes to a *single*
			// backslash (`\?\C:\Windows`), which is an ordinary name and
			// would sail past the policy — the test would then be green on
			// a bug. `r"\\?\C:\Windows"` is the real prefix.
			let verbatim = check_outdir_policy(r"\\?\C:\Windows", Path::new(r"\\?\C:\Windows"))
				.expect_err("a verbatim spelling must be refused too");
			assert_eq!(verbatim.code, CODE_OUTDIR_NOT_ALLOWED, "got: {verbatim}");
			// A UNC share is **not** on the blacklist: stripped, the prefix
			// leaves a server name (`\\Windows`), which no `SENSITIVE_ROOTS`
			// entry matches, so the policy *allows* it. Asserting a refusal
			// here would be unsatisfiable and would panic the Windows CI
			// job. The allowed spelling is checked without touching the
			// filesystem: only the `requested` string is judged for the
			// sensitive-root rule, and a server name matches none.
			let unc_stripped = strip_verbatim_prefix(r"\\?\UNC\server\share");
			assert_eq!(
				unc_stripped, r"\\server\share",
				"the UNC prefix must become a UNC path, not a bare name"
			);
			// …and that UNC path is refused as an outdir: an export
			// target must be a local directory — an SMB share would
			// leak the user's credentials on Windows.
			let unc_refused = check_outdir_policy(&unc_stripped, Path::new("C:\\"))
				.expect_err("a UNC outdir must be refused");
			assert_eq!(
				unc_refused.code, CODE_OUTDIR_NOT_ALLOWED,
				"got: {unc_refused}"
			);
			// An ordinary directory under the verbatim spelling still
			// passes — the prefix changes nothing about the rules.
			let ok = std::env::temp_dir();
			let ok_verbatim = format!(r"\\?\{}", ok.display());
			check_outdir_policy(&ok_verbatim, Path::new(&ok_verbatim))
				.expect("an ordinary verbatim target must be allowed");
		}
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

	/// The sweep takes a corpse (owner pid that no longer exists) and
	/// keeps a live export and a fresh pre-pid leftover: the "don't
	/// delete what a concurrent run is writing" side of the contract.
	#[test]
	fn staging_sweep_takes_corpses_and_keeps_live_dirs() {
		let outdir = std::env::temp_dir().join(format!("oak-staging-sweep-{}", std::process::id()));
		let _ = fs::remove_dir_all(&outdir);
		fs::create_dir_all(&outdir).expect("outdir");
		// A corpse: u32::MAX can never be a live pid on Linux.
		let corpse = outdir.join(".oak-staging-4294967295-0-0");
		fs::create_dir(&corpse).expect("corpse dir");
		fs::write(corpse.join(".oak-owner"), "4294967295").expect("owner");
		// A live export: our own pid.
		let live = outdir.join(format!(".oak-staging-{}-0-0", std::process::id()));
		fs::create_dir(&live).expect("live dir");
		fs::write(live.join(".oak-owner"), std::process::id().to_string()).expect("owner");
		// A pre-pid leftover with no owner file: never swept now.
		let fresh = outdir.join(".oak-staging-legacy-0-0");
		fs::create_dir(&fresh).expect("fresh dir");
		// Same-prefix user backup holding real data (P0 negative): the
		// sweep must not touch it.
		let user_backup = outdir.join(".oak-staging-backup-2024");
		fs::create_dir(&user_backup).expect("backup dir");
		fs::write(user_backup.join("important.txt"), "do not eat").expect("file");
		// A symlink whose *target* is a dead-owner staging dir **outside**
		// the swept directory. Pointing it at `live` would prove nothing
		// (a live target survives either way); pointing it at `corpses`
		// would be eaten with the corpse. The victim here is only
		// reachable through the link, so a sweep that followed symlinks
		// would delete it — the lstat guard is what keeps it.
		#[cfg(unix)]
		let victim_name = format!("oak-staging-victim-{}", std::process::id());
		let victim = std::env::temp_dir().join(victim_name);
		#[cfg(unix)]
		{
			fs::create_dir(&victim).expect("victim dir");
			fs::write(victim.join(".oak-owner"), "4294967295").expect("victim owner");
			fs::write(victim.join("payload.bin"), b"only reachable via the link").expect("payload");
		}
		#[cfg(unix)]
		let link = outdir.join(".oak-staging-link");
		#[cfg(unix)]
		std::os::unix::fs::symlink(&victim, &link).expect("symlink");

		sweep_orphan_staging(&outdir);

		assert!(!corpse.exists(), "a dead owner's dir must be swept");
		assert!(live.exists(), "a live owner's dir must be kept");
		assert!(
			fresh.exists(),
			"an ownerless dir must be kept, not aged out"
		);
		assert!(
			user_backup.exists(),
			"a same-prefix user backup must never be swept"
		);
		assert!(
			user_backup.join("important.txt").exists(),
			"its contents must survive"
		);
		#[cfg(unix)]
		{
			assert!(
				link.symlink_metadata().is_ok(),
				"a symlink must not be unlinked by the sweep"
			);
			assert!(
				victim.join("payload.bin").exists(),
				"the symlink target must survive: the sweep must not follow the link"
			);
			let _ = fs::remove_dir_all(&victim);
		}
		let _ = fs::remove_dir_all(&outdir);
	}

	/// The pure decision: only a dead owner frees; no owner pid means no
	/// safe probe, so nothing is ever swept on an age hunch.
	#[test]
	fn orphan_decision_is_conservative() {
		assert!(
			!staging_is_orphan(None),
			"no owner pid -> never sweep (miss, never eat)"
		);
		#[cfg(unix)]
		{
			assert!(
				staging_is_orphan(Some(4294967295)),
				"dead owner goes even when fresh"
			);
			assert!(
				!staging_is_orphan(Some(std::process::id())),
				"live owner stays even when old"
			);
		}
	}
}
