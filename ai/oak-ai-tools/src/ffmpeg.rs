//! Minimal `ffmpeg` process wrapper: one invocation per call, every
//! argument passed individually through [`std::process::Command::arg`]
//! (never through a shell — the tool face runs on paths a model
//! supplied, so a string command line would be a command-injection hole).
//!
//! The five analysis filters are parsed from the raw `stderr`/`stdout`
//! ffmpeg prints; this module only *runs* and *classifies*, the parsers
//! live in [`crate::tools::analysis`].

use std::io::Read;
use std::path::Path;
use std::process::{Child, Command, Stdio};
use std::time::{Duration, Instant};

use serde_json::json;

use crate::error::ToolError;

/// The gap id reported when `ffmpeg` is absent from `PATH`.
pub const GAP_FFMPEG_MISSING: &str = "GAP_ANALYSIS_FFMPEG";

/// Prefix used by this crate's own scratch directories under the system
/// temp root (test fixtures and any temporary file this layer creates).
pub const ENV_ROOT_PREFIX: &str = "oak_ai_tools";

/// Wall-clock ceiling for one `ffmpeg` run: a hostile or looping input
/// must not pin the caller forever.
pub const RUN_TIMEOUT: Duration = Duration::from_secs(60);

/// Wall-clock ceiling for one `analysis.*` tool call — the *whole* call,
/// not one subprocess.
///
/// The worst case is not `RUN_TIMEOUT`: `export_thumbnails` runs up to
/// 240 `times` points (or `MAX_FRAMES` interval ticks) *serially*, each
/// with its own ffmpeg run plus probes, so without a call-level ceiling a
/// single call could pin the caller for hours. [`TimeBudget`] is what
/// every executor starts with; `None` restores the old unbounded loop for
/// callers that opt out, `Duration::ZERO` is the tested "cut immediately"
/// injection point.
pub const CALL_WALL_CLOCK_BUDGET: Duration = Duration::from_secs(300);

/// Remaining wall-clock budget of one tool call, carried by the caller
/// from the call's start into every subprocess it spawns.
///
/// Subprocesses are *always* capped by [`PROBE_TIMEOUT`]/[`RUN_TIMEOUT`];
/// this budget is the call-level layer above them, checked before each
/// spawn and passed as the wait ceiling when it is smaller, so a small
/// injected budget also caps a single long run instead of letting it run
/// to its full per-run timeout first.
#[derive(Debug, Clone, Copy)]
pub struct TimeBudget {
	/// The instant the call started.
	started: Instant,
	/// Call ceiling; `None` means no call-level ceiling.
	total: Option<Duration>,
}

impl std::fmt::Display for TimeBudget {
	fn fmt(&self, f: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
		match self.total {
			Some(total) => write!(f, "{}s", total.as_secs()),
			None => write!(f, "unbounded"),
		}
	}
}

impl TimeBudget {
	/// The standard budget of [`CALL_WALL_CLOCK_BUDGET`] for one call.
	pub fn start() -> Self {
		Self::with_total(Some(CALL_WALL_CLOCK_BUDGET))
	}

	/// An explicit ceiling; `None` disables the call-level budget.
	pub fn with_total(total: Option<Duration>) -> Self {
		Self {
			started: Instant::now(),
			total,
		}
	}

	/// The ceiling for this call, when one is configured.
	pub fn total(&self) -> Option<Duration> {
		self.total
	}

	/// Wall-clock already spent by the call.
	pub fn elapsed(&self) -> Duration {
		self.started.elapsed()
	}

	/// True when the call-level ceiling has passed, or when a positive
	/// ceiling has none of its budget left (so the next subprocess is
	/// refused before it spawns).
	///
	/// With no ceiling configured the call is unbounded and never
	/// exhausted.
	pub fn exhausted(&self) -> bool {
		match self.total {
			None => false,
			Some(total) if total.is_zero() => true,
			Some(total) => self.started.elapsed() >= total,
		}
	}

	/// The ceiling for the *next* subprocess: the call-level remainder
	/// when it is tighter than the caller's own per-run timeout, so a
	/// small injected budget cuts a single long run short too.
	pub fn run_timeout(&self, run: Duration) -> Duration {
		match self.total {
			Some(total) => run.min(total.saturating_sub(self.started.elapsed())),
			None => run,
		}
	}
}

/// A subprocess hit the call-level wall-clock ceiling instead of its own
/// per-run timeout: an honest failure, never a success.
///
/// The message carries both durations so the caller can tell "the run
/// was slow" from "the whole call ran out of budget".
pub fn budget_timeout_err(tool: &str, run: Duration, budget: Duration) -> ToolError {
	ToolError::new(
		crate::error::CODE_BACKEND,
		format!(
			"analysis ran out of wall-clock budget after {budget:?} (one run's own \
			 limit is {run:?}) and was stopped"
		),
	)
	.with_tool(tool)
}

/// Wall-clock ceiling for one `ffprobe` probe (metadata only, much
/// shorter than a full decode).
pub const PROBE_TIMEOUT: Duration = Duration::from_secs(15);

/// Cap on captured stdout+stderr bytes per run: the log channel is read
/// into memory, so an input that floods it must be truncated, not
/// buffered without bound.
pub const MAX_CAPTURE_BYTES: usize = 8 * 1024 * 1024;

/// True when an `ffmpeg -version` probe succeeds on this machine.
pub fn ffmpeg_available() -> bool {
	Command::new("ffmpeg")
		.arg("-version")
		.stdin(Stdio::null())
		.stdout(Stdio::null())
		.stderr(Stdio::null())
		.status()
		.map(|status| status.success())
		.unwrap_or(false)
}

/// The error every analysis tool returns when ffmpeg cannot be spawned:
/// a *structured* capability gap, never a fabricated success.
pub fn missing_ffmpeg() -> ToolError {
	ToolError::unsupported(
		GAP_FFMPEG_MISSING,
		"ffmpeg was not found on PATH; install ffmpeg or expose it to the process \
		 to use the analysis.* tools",
	)
}

/// The Windows verbatim/device spellings written with forward slashes:
/// Input-file gate: exists, is a regular file, is readable.
pub fn check_input(src: &str) -> Result<(), ToolError> {
	// Windows UNC and device spellings come first — one decision
	// point with the outdir gate: `is_unc_or_device_spelling`
	// recognises the markers *before* stripping them (`\\server`,
	// `//server`, `\/server`, `/\server`, `\\.\…`, `//./…`,
	// `\\?\…`/`//?/…` non-drive), refuses them all before the
	// filesystem is touched, and allows the verbatim drive form
	// `\\?\C:\…`/`//?/C:/…` exactly like `check_outdir_policy` does
	// (review P3① unified the two gates; on Windows ffmpeg would
	// happily fetch a refused network share, leaking the user's
	// credentials (NTLM) with zero confirmation, and a plain
	// `Path::exists` cannot tell a share from a missing file).
	if crate::tools::analysis_exec::is_unc_or_device_spelling(src) {
		return Err(ToolError::invalid_params(format!(
			"input is a Windows UNC/device path, not a local file: {src}"
		)));
	}
	let path = Path::new(src);
	if !path.exists() {
		return Err(ToolError::not_found(format!("input file not found: {src}")));
	}
	if !path.is_file() {
		return Err(ToolError::invalid_params(format!(
			"input is not a regular file: {src}"
		)));
	}
	if !path.metadata().map(|m| m.len() > 0).unwrap_or(false) {
		return Err(ToolError::invalid_params(format!(
			"input file is empty: {src}"
		)));
	}
	Ok(())
}

/// `args` with `-protocol_whitelist file` inserted immediately before
/// every `-i`.
///
/// An analysis input is always a local file ([`check_input`]), but the
/// *content* can name other protocols: a `.m3u8`/`.sdp` passed as the
/// input makes ffmpeg/ffprobe resolve its URIs, turning a local read
/// into an outbound request (SSRF) or an SMB fetch (credential leak).
/// The whitelist is an input option, so it must sit directly before
/// the `-i` it applies to; outputs are unaffected.
///
/// Options that consume the next argv as their value skip that value
/// position: it is data (a format name, a filename…), never a marker —
/// otherwise a literal `-i` as an option value (review P3③, e.g.
/// `-f -i`) would get a whitelist injected into it. `-i` itself
/// consumes its filename the same way. Options absent from the list
/// keep the positional scan they always had.
///
/// **Extension rule**: whenever the tools start passing a new
/// value-taking option, add it to `VALUE_TAKING` in the same change —
/// a missed entry scans the option's value as a position, and a
/// literal `-i` there would get the whitelist misplaced (the first
/// version of this table missed `-loglevel`, `-v`, `-of`,
/// `-select_streams`, `-show_entries`, `-update` — all covered by
/// `local_only_args_covers_probe_and_log_options`).
pub fn local_only_args<'a>(args: &[&'a str]) -> Vec<&'a str> {
	/// ffmpeg options whose value is the next argv entry.
	const VALUE_TAKING: &[&str] = &[
		"-f",
		"-c",
		"-c:v",
		"-c:a",
		"-c:s",
		"-b",
		"-b:v",
		"-b:a",
		"-r",
		"-s",
		"-pix_fmt",
		"-profile_v",
		"-level",
		"-t",
		"-ss",
		"-to",
		"-ts",
		"-q:v",
		"-q:a",
		"-metadata",
		"-map",
		"-vf",
		"-af",
		"-filter",
		"-filter_complex",
		"-filter_script",
		"-attach",
		"-threads",
		"-movflags",
		"-time_base",
		"-hls_time",
		"-hls_list_size",
		"-hls_segment_filename",
		"-start_number",
		"-video_track_timescale",
		"-frames:v",
		"-frames:a",
		"-loglevel",
		"-v",
		"-of",
		"-select_streams",
		"-show_entries",
		"-update",
	];
	let mut out: Vec<&str> = Vec::with_capacity(args.len() + 4);
	let mut skip_value = false;
	for arg in args {
		if skip_value {
			// This argv is an option's value (or an input filename):
			// data, not a marker — pass it through untouched.
			out.push(arg);
			skip_value = false;
			continue;
		}
		if *arg == "-i" {
			out.push("-protocol_whitelist");
			out.push("file");
			out.push(arg);
			// The input filename follows and must not be scanned.
			skip_value = true;
			continue;
		}
		out.push(arg);
		if VALUE_TAKING.contains(arg) {
			skip_value = true;
		}
	}
	out
}

/// Captured result of one ffmpeg run: exit status, stdout, stderr.
pub struct Capture {
	/// Process exit code (`None` when killed by a signal).
	pub code: Option<i32>,
	/// Everything ffmpeg wrote to stdout.
	pub out: String,
	/// Everything ffmpeg wrote to stderr (the log channel the filters log to).
	pub err: String,
	/// Either stream hit the 8 MiB capture cap: the bytes past it were
	/// drained and dropped. Callers that parse a stream must treat it
	/// as cut — `run_checked` refuses a truncated stderr outright.
	pub truncated: bool,
	/// stderr specifically hit the cap (the stream every analysis tool
	/// parses). `truncated` is the OR of both streams.
	pub stderr_truncated: bool,
}

/// Runs `ffmpeg` with `args` (each passed as one argv entry, no shell) and
/// captures both streams.
///
/// A spawn failure is either the missing-binary gap (spawn error on
/// `ffmpeg`) or an IO error; a non-zero exit is *not* turned into an error
/// here — callers classify the code together with the captured text
/// (ffmpeg's exit codes are wide: 254 = no such input, 251 = output
/// open failed, 234 = no stream for the filtergraph).
pub fn run(args: &[&str]) -> Result<Capture, ToolError> {
	run_within(args, RUN_TIMEOUT, "ffmpeg", None)
}

/// [`run`] with an explicit per-run ceiling: the call-level remainder
/// from a [`TimeBudget`] when it is tighter than [`RUN_TIMEOUT`].
pub fn run_within(
	args: &[&str],
	timeout: Duration,
	tool: &str,
	budget: Option<Duration>,
) -> Result<Capture, ToolError> {
	let mut cmd = Command::new("ffmpeg");
	// Never `-c`: argv is built entry by entry, paths with spaces or
	// shell metacharacters stay inert data. `-protocol_whitelist file`
	// is inserted before each `-i` so a playlist-style input cannot
	// make the child fetch a URL or a network share.
	let args = local_only_args(args);
	for arg in &args {
		cmd.arg(arg);
	}
	let child = cmd
		.stdin(Stdio::null())
		.stdout(Stdio::piped())
		.stderr(Stdio::piped())
		.spawn()
		.map_err(|err| {
			if err.kind() == std::io::ErrorKind::NotFound {
				missing_ffmpeg()
			} else {
				ToolError::new(
					crate::error::CODE_IO,
					format!("failed to spawn ffmpeg: {err}"),
				)
			}
		})?;
	// A zero (or exhausted) ceiling must not become "wait forever": a
	// budget already spent still gets a fresh, minimal window so the
	// child is spawned, waited on and killed, and the caller sees the
	// budget failure instead of a hang. That window is the call's
	// budget, not ffmpeg's own per-run timeout — `wait_bounded` is told
	// which it is so the failure says the right thing.
	let (wait, spent) = if timeout.is_zero() {
		// One scheduling tick is enough for `try_wait` to observe a
		// child that never even started its work.
		(Duration::from_millis(1), Some(timeout))
	} else {
		(timeout, budget)
	};
	let output = wait_bounded(child, wait, "ffmpeg", tool, spent)?;
	Ok(Capture {
		code: output.status.code(),
		out: output.stdout,
		err: output.stderr,
		truncated: output.stdout_truncated || output.stderr_truncated,
		stderr_truncated: output.stderr_truncated,
	})
}

/// A finished run's captured streams, already decoded and size-capped.
pub struct BoundedOutput {
	/// Process exit status (`None` when killed by a signal).
	pub status: std::process::ExitStatus,
	/// stdout, truncated at [`MAX_CAPTURE_BYTES`].
	pub stdout: String,
	/// stderr, truncated at [`MAX_CAPTURE_BYTES`].
	pub stderr: String,
	/// stdout hit the byte cap: the bytes past it were drained and
	/// dropped. The stream is incomplete — callers that parse it must
	/// treat the output as cut, never as a whole.
	pub stdout_truncated: bool,
	/// stderr hit the byte cap (same contract as [`Self::stdout_truncated`]).
	pub stderr_truncated: bool,
}

/// Waits for `child` with a wall-clock ceiling and a per-stream byte cap.
///
/// On timeout the child is killed and reaped (no orphan, no zombie) and
/// the error names the tool, so the caller's message is actionable.
pub fn wait_bounded(
	mut child: Child,
	timeout: Duration,
	label: &str,
	tool: &str,
	budget: Option<Duration>,
) -> Result<BoundedOutput, ToolError> {
	let mut stdout = child.stdout.take();
	let mut stderr = child.stderr.take();
	// The reader threads drain both pipes while we wait: without them a
	// chatty child fills the pipe and deadlocks against `try_wait`.
	// Non-blocking reads + a hard deadline — **unix only**: a
	// descendant that outlives the child and holds the pipe open must
	// not pin the thread forever — silence ends the read at the
	// deadline (bounded exit). Without the `cfg(unix)` guard the
	// non-blocking flag would not compile on Windows; non-unix keeps
	// the original blocking read, where a silent descendant can still
	// hold this reader past the deadline (pre-existing Windows
	// behaviour, unchanged by this fix).
	#[cfg(unix)]
	{
		use std::os::unix::io::AsRawFd;
		if let Some(pipe) = stdout.as_ref() {
			unsafe {
				libc::fcntl(pipe.as_raw_fd(), libc::F_SETFL, libc::O_NONBLOCK);
			}
		}
		if let Some(pipe) = stderr.as_ref() {
			unsafe {
				libc::fcntl(pipe.as_raw_fd(), libc::F_SETFL, libc::O_NONBLOCK);
			}
		}
	}
	let reader_deadline = Some(Instant::now() + timeout + Duration::from_millis(2_750));
	let (tx, rx) = std::sync::mpsc::channel();
	let out_tx = tx.clone();
	std::thread::spawn(move || {
		let mut buf = Vec::new();
		// (io reached EOF without error, hit the byte cap): a truncated
		// stream is *not* an io failure — the cut itself travels as its
		// own flag instead of being folded into "incomplete".
		let (io_ok, truncated) = match stdout.as_mut() {
			None => (true, false),
			Some(pipe) => match read_capped(pipe, &mut buf, reader_deadline) {
				Ok(was_truncated) => (true, was_truncated),
				Err(_) => (false, false),
			},
		};
		let _ = out_tx.send((false, buf, io_ok, truncated));
	});
	let err_tx = tx.clone();
	std::thread::spawn(move || {
		let mut buf = Vec::new();
		let (io_ok, truncated) = match stderr.as_mut() {
			None => (true, false),
			Some(pipe) => match read_capped(pipe, &mut buf, reader_deadline) {
				Ok(was_truncated) => (true, was_truncated),
				Err(_) => (false, false),
			},
		};
		let _ = err_tx.send((true, buf, io_ok, truncated));
	});
	drop(tx);
	let deadline = Instant::now() + timeout;
	let status = loop {
		match child.try_wait() {
			Ok(Some(status)) => break status,
			Ok(None) => {
				if Instant::now() >= deadline {
					let _ = child.kill();
					let _ = child.wait();
					// A ceiling tighter than the run's own timeout is the
					// *call's* wall-clock budget running out, not ffmpeg
					// being slow: name the one that actually cut it short.
					let reason = match budget {
						Some(budget) => format!(
							"{label} was killed: the call's wall-clock budget of {budget:?} ran out mid-run"
						),
						None => {
							format!("{label} exceeded the {timeout:?} time limit and was killed")
						}
					};
					return Err(ToolError::new(crate::error::CODE_BACKEND, reason).with_tool(tool));
				}
				std::thread::sleep(Duration::from_millis(10));
			}
			Err(err) => {
				let _ = child.kill();
				let _ = child.wait();
				return Err(ToolError::new(
					crate::error::CODE_IO,
					format!("waiting for {label} failed: {err}"),
				)
				.with_tool(tool));
			}
		}
	};
	// Collect what the readers captured without an unbounded join: a
	// descendant that outlives the child can keep a pipe open forever.
	let mut out: Option<Vec<u8>> = None;
	let mut err: Option<Vec<u8>> = None;
	let mut io_failed = false;
	let mut stdout_truncated = false;
	let mut stderr_truncated = false;
	let grace = Instant::now() + Duration::from_millis(750);
	while (out.is_none() || err.is_none()) && Instant::now() < grace {
		match rx.recv_timeout(grace.saturating_duration_since(Instant::now())) {
			Ok((is_err, buf, io_ok, truncated)) => {
				io_failed |= !io_ok;
				if is_err {
					err = Some(buf);
					stderr_truncated = truncated;
				} else {
					out = Some(buf);
					stdout_truncated = truncated;
				}
			}
			Err(_) => break,
		}
	}
	// A stream that never arrived (io error, descendant holding the
	// pipe) is a real failure. A stream that arrived *cut* is not: the
	// truncation flags travel on `BoundedOutput` so the caller can say
	// "output truncated" instead of guessing.
	if status.success() && (io_failed || out.is_none() || err.is_none()) {
		return Err(ToolError::new(
			crate::error::CODE_BACKEND,
			format!(
				"{label} output incomplete (a stream ended early or was held open). Analyze a shorter interval."
			),
		)
		.with_tool(tool));
	}
	let stdout = out.unwrap_or_default();
	let stderr = err.unwrap_or_default();
	Ok(BoundedOutput {
		status,
		stdout: String::from_utf8_lossy(&stdout).into_owned(),
		stderr: String::from_utf8_lossy(&stderr).into_owned(),
		stdout_truncated,
		stderr_truncated,
	})
}

/// Reads `reader` to EOF, keeping at most [`MAX_CAPTURE_BYTES`].
///
/// The pipe must be drained to EOF even after the cap is reached:
/// stopping early drops `ChildStdout`/`ChildStderr`, the kernel closes the
/// pipe, and the child dies of SIGPIPE/EPIPE instead of exiting on its
/// own (a real failure for chatty output like ebur128). Bytes past the
/// cap are discarded while the read continues, so the child always sees
/// a live pipe and a normal exit.
fn read_capped<R: Read>(
	reader: &mut R,
	buf: &mut Vec<u8>,
	deadline: Option<Instant>,
) -> std::io::Result<bool> {
	let mut truncated = false;
	let mut chunk = [0u8; 8192];
	loop {
		match reader.read(&mut chunk) {
			Ok(0) => break,
			Ok(n) => {
				// Only the bytes that still fit are kept; the rest is drained.
				let take = n.min(MAX_CAPTURE_BYTES.saturating_sub(buf.len()));
				truncated |= take < n;
				buf.extend_from_slice(&chunk[..take]);
			}
			Err(err) if err.kind() == std::io::ErrorKind::WouldBlock => {
				// The pipe is non-blocking (wait_bounded sets it) and
				// silent: keep polling until the deadline instead of
				// sleeping forever on a holder that never sends EOF.
				if let Some(deadline) = deadline
					&& Instant::now() >= deadline
				{
					return Err(std::io::Error::new(
						std::io::ErrorKind::TimedOut,
						"capture deadline reached with the pipe still open",
					));
				}
				std::thread::sleep(Duration::from_millis(10));
			}
			// A signal interrupted the read: that is not a stream
			// failure, so retry — but on the same deadline as the
			// WouldBlock poll, or a stream that only ever interrupts
			// would spin here forever.
			Err(err) if err.kind() == std::io::ErrorKind::Interrupted => {
				if let Some(deadline) = deadline
					&& Instant::now() >= deadline
				{
					return Err(std::io::Error::new(
						std::io::ErrorKind::TimedOut,
						"capture deadline reached with the pipe still open",
					));
				}
				std::thread::sleep(Duration::from_millis(10));
			}
			Err(err) => return Err(err),
		}
	}
	Ok(truncated)
}

/// Refuses a capture whose stderr was cut at the byte cap: every
/// analysis tool parses the stderr log (silence/scene/black markers,
/// the ebur128 summary), so a truncated log is incomplete data, not a
/// result. The message says "truncated" explicitly — the model and the
/// user see why, instead of a silently wrong parse.
fn check_stderr_truncation(cap: &Capture, tool: &str) -> Result<(), ToolError> {
	if cap.stderr_truncated {
		return Err(ToolError::new(
			crate::error::CODE_BACKEND,
			format!(
				"{tool}: ffmpeg stderr exceeded the {MAX_CAPTURE_BYTES}-byte capture cap \
				 and was truncated — the analysis log is incomplete. Analyze a shorter interval."
			),
		)
		.with_tool(tool));
	}
	Ok(())
}

/// Runs ffmpeg and requires a zero exit; on failure the message carries the
/// code plus the last stderr lines so the model can act on it.
pub fn run_checked(args: &[&str], tool: &str) -> Result<Capture, ToolError> {
	run_checked_within(args, tool, RUN_TIMEOUT, None)
}

/// [`run_checked`] with the call-level [`TimeBudget`] layered in.
///
/// The budget is checked *before* the spawn — an already-exhausted call
/// never starts another subprocess — and tightens the wait ceiling when
/// it is smaller than `run`, so a small injected budget also cuts a
/// single long run short. The resulting error carries the run's timeout
/// *and* the call's wall-clock budget, so the failure reads as "the call
/// ran out of time" instead of "ffmpeg was slow".
pub fn run_checked_within(
	args: &[&str],
	tool: &str,
	run: Duration,
	budget: Option<&TimeBudget>,
) -> Result<Capture, ToolError> {
	if let Some(budget) = budget
		&& budget.exhausted()
	{
		return Err(budget_timeout_err(tool, run, budget.total().unwrap_or(run)));
	}
	let cap = match budget {
		Some(budget) => {
			let window = budget.run_timeout(run);
			run_within(args, window, tool, (window < run).then_some(window))?
		}
		None => run_within(args, run, tool, None)?,
	};
	check_stderr_truncation(&cap, tool)?;
	if cap.code == Some(0) {
		return Ok(cap);
	}
	Err(ToolError::new(
		crate::error::CODE_BACKEND,
		format!(
			"ffmpeg failed with exit code {:?} for '{tool}': {}",
			cap.code,
			tail(&cap.err, 6)
		),
	))
	.map_err(|e| e.with_tool(tool))
}

/// Last `n` non-empty lines of `text`, joined — the part of ffmpeg's log
/// that names the actual failure.
pub fn tail(text: &str, n: usize) -> String {
	let lines: Vec<&str> = text.lines().filter(|l| !l.trim().is_empty()).collect();
	let start = lines.len().saturating_sub(n);
	lines[start..].join(" | ")
}

/// Structured "ffmpeg ran but produced nothing for this filter" — raised
/// when a filter that must emit markers printed none *and* the run cannot
/// be explained by "this input has no such stream" (checked by the caller
/// against the input's streams).
pub fn no_markers(tool: &str, detail: &str) -> ToolError {
	ToolError::new(
		crate::error::CODE_BACKEND,
		format!("'{tool}' found no markers: {detail}"),
	)
	.with_tool(tool)
}

/// Input stream probe via `ffprobe` — used to give an honest error when a
/// filter found nothing because the stream type is absent (a silent clip
/// really has no silence; a video with no audio track has no loudness).
pub fn probe_has_audio(src: &str) -> Result<bool, ToolError> {
	probe_stream(src, "a")
}

/// Same probe for a video stream.
pub fn probe_has_video(src: &str) -> Result<bool, ToolError> {
	probe_stream(src, "v")
}

fn probe_stream(src: &str, kind: &str) -> Result<bool, ToolError> {
	// `-i` so a `-`-leading filename cannot be parsed as a flag; the run
	// is bounded in time and output size like every other subprocess here.
	// `-protocol_whitelist file` sits directly before `-i` for the same
	// reason [`run_within`] adds it: a playlist-style input must not
	// turn this probe into an outbound request.
	let args: [&str; 10] = [
		"-v",
		"error",
		"-select_streams",
		kind,
		"-show_entries",
		"stream=index",
		"-of",
		"csv=p=0",
		"-i",
		src,
	];
	let mut cmd = Command::new("ffprobe");
	cmd.args(local_only_args(&args));
	let child = cmd
		.stdin(Stdio::null())
		.stdout(Stdio::piped())
		.stderr(Stdio::piped())
		.spawn()
		.map_err(|err| {
			if err.kind() == std::io::ErrorKind::NotFound {
				missing_ffmpeg()
			} else {
				ToolError::new(
					crate::error::CODE_IO,
					format!("failed to spawn ffprobe: {err}"),
				)
			}
		})?;
	let output = wait_bounded(child, PROBE_TIMEOUT, "ffprobe", "ffprobe", None)?;
	let code = output.status.code();
	if code != Some(0) {
		// ffprobe exits 1 on a missing file; the input gate already ran,
		// so this is an unreadable/corrupt input.
		return Err(ToolError::new(
			crate::error::CODE_IO,
			format!("ffprobe failed for '{src}': {}", tail(&output.stderr, 3)),
		));
	}
	Ok(!output.stdout.trim().is_empty())
}

/// Small helper so failure payloads can name the tool uniformly.
pub fn error_json(err: &ToolError) -> serde_json::Value {
	json!({ "code": err.code, "message": err.message })
}

#[cfg(test)]
mod tests {
	use super::*;

	/// `-protocol_whitelist file` is an *input* option: it must sit
	/// directly before every `-i`, cover each input of a multi-input
	/// command, and leave an input-less run untouched (re-review 12-15
	/// #5: a playlist-style input must not become an outbound request).
	/// [Review P3③] An option's value is data, not a marker: with
	/// `-f -i`, the literal `-i` is the format name and must not get
	/// a whitelist injected in front of it — only the real input
	/// marker gets guarded, and `-i`'s own filename slot is skipped
	/// so a value that happens to be `-i` is passed through too.
	#[test]
	fn local_only_args_skips_option_values() {
		let out = local_only_args(&["-f", "-i", "-i", "clip.mp4"]);
		assert_eq!(
			out,
			vec!["-f", "-i", "-protocol_whitelist", "file", "-i", "clip.mp4"],
			"the option value must not be treated as an input marker"
		);
		assert_eq!(
			out.iter().filter(|a| **a == "-protocol_whitelist").count(),
			1,
			"exactly one whitelist, directly before the real input"
		);
		// `-i`'s filename slot: a literal `-i` value passes through,
		// guarded exactly once.
		let once = local_only_args(&["-i", "-i"]);
		assert_eq!(
			once,
			vec!["-protocol_whitelist", "file", "-i", "-i"],
			"the input filename is data, not a second marker"
		);
	}

	/// [P3 table follow-up] Every value-taking option the tools actually pass
	/// must sit in `VALUE_TAKING`: with its value set to the literal
	/// `-i`, the whitelist may only land before the real input
	/// marker. The loop pins each entry the first table missed —
	/// `-loglevel`, `-v`, `-of`, `-select_streams`, `-show_entries`,
	/// `-update` — so a future removal fails here.
	#[test]
	fn local_only_args_covers_probe_and_log_options() {
		for opt in [
			"-loglevel",
			"-v",
			"-of",
			"-select_streams",
			"-show_entries",
			"-update",
		] {
			let out = local_only_args(&[opt, "-i", "-i", "in.mp4"]);
			assert_eq!(
				out,
				vec![opt, "-i", "-protocol_whitelist", "file", "-i", "in.mp4"],
				"{opt}: the value slot must not be treated as an input marker"
			);
		}
	}

	#[test]
	fn local_only_args_guards_every_input() {
		let guarded = local_only_args(&["-y", "-i", "in.m3u8", "-f", "null", "-"]);
		assert_eq!(
			guarded,
			vec![
				"-y",
				"-protocol_whitelist",
				"file",
				"-i",
				"in.m3u8",
				"-f",
				"null",
				"-"
			],
			"the whitelist belongs directly before the input it applies to"
		);
		let two = local_only_args(&["-i", "a.mp4", "-ss", "1", "-i", "b.mp4"]);
		let inputs: Vec<usize> = two
			.iter()
			.enumerate()
			.filter(|(_, arg)| **arg == "-i")
			.map(|(ix, _)| ix)
			.collect();
		assert_eq!(inputs.len(), 2, "both inputs must be guarded");
		for ix in inputs {
			assert_eq!(
				&two[ix - 2..ix],
				["-protocol_whitelist", "file"],
				"each -i is preceded by the whitelist"
			);
		}
		// `-version` has no input: nothing to guard, nothing changed.
		assert_eq!(local_only_args(&["-version"]), vec!["-version"]);
	}

	/// Windows UNC and device spellings are refused by spelling alone,
	/// before the filesystem is consulted — on any platform, and with
	/// the rule named (not a misleading "not found").
	#[test]
	fn check_input_refuses_unc_and_device_paths() {
		for src in [
			r"\\server\share\clip.mp4",
			r"\\?\UNC\server\share\clip.mp4",
			r"\\.\pipe\ffmpeg",
			// Non-drive verbatim is a namespace, not a local file
			// (review P3①: refused here exactly like the outdir gate).
			r"\\?\device\pipe",
		] {
			let err = check_input(src).expect_err("UNC/device must be refused");
			assert!(
				err.message.contains("UNC/device"),
				"the refusal must name the rule for {src}: {err}"
			);
			assert!(
				!err.message.contains("not found"),
				"the spelling rule must run before the existence check: {err}"
			);
		}
	}

	/// [Review P3①] The verbatim *drive* form — upper or lower case,
	/// backslash or forward slash — is a local path: the input gate
	/// must allow it exactly like the outdir gate does (it used to be
	/// refused, fail-closing Windows long-path inputs). Missing here
	/// is reported as not-found, never as a UNC/device refusal.
	#[test]
	fn check_input_allows_verbatim_drive_forms() {
		for src in [
			r"\\?\C:\clips\a.mp4",
			r"\\?\c:\clips\a.mp4",
			"//?/C:/clips/a.mp4",
		] {
			let err = check_input(src).expect_err("no such file on this platform");
			assert!(
				!err.message.contains("UNC/device"),
				"the verbatim drive form is local, not UNC: {src} => {err}"
			);
		}
	}

	/// The mixed first-separator twins `\/server/share` and
	/// `/\server/share`: Windows normalises either to a double
	/// separator, i.e. a UNC prefix, so the input gate must refuse
	/// them exactly like `\\`/`//` (re-review round 2 P1, fail-closed
	/// family) — before `exists()` can reach for the share.
	#[test]
	fn check_input_refuses_mixed_slash_unc_spellings() {
		for src in [r"\/server/share/clip.mp4", r"/\server/share/clip.mp4"] {
			let err = check_input(src).expect_err("mixed-slash UNC must be refused");
			assert!(
				err.message.contains("UNC/device"),
				"the refusal must name the rule for {src}: {err}"
			);
			assert!(
				!err.message.contains("not found"),
				"the spelling rule must run before the existence check: {err}"
			);
		}
	}

	/// The forward-slash spellings Windows parses as the same UNC/
	/// device prefixes (rust-lang/rust#154164) must hit the identical
	/// refusal — a `//server/share` input used to slip past the
	/// backslash-only guard and reach `exists()`, which on Windows
	/// fetches the share and leaks NTLM credentials. The verbatim
	/// *drive* form `//?/C:/…` is a local file and is not refused as
	/// UNC (it simply does not exist here).
	#[test]
	fn check_input_refuses_forward_slash_unc_spellings() {
		for src in [
			"//server/share/clip.mp4",
			"//?/UNC/server/share/clip.mp4",
			"//./pipe/ffmpeg",
		] {
			let err = check_input(src).expect_err("forward-slash UNC/device must be refused");
			assert!(
				err.message.contains("UNC/device"),
				"the refusal must name the rule for {src}: {err}"
			);
			assert!(
				!err.message.contains("not found"),
				"the spelling rule must run before the existence check: {err}"
			);
		}
		// `//?/C:/…` normalises to a drive path: refused only as
		// missing, never as UNC — a guard that ate it would break
		// legitimate verbatim inputs on Windows.
		let err = check_input("//?/C:/no/such/file.mp4")
			.expect_err("no such file on this platform either");
		assert!(
			!err.message.contains("UNC/device"),
			"the verbatim drive form is local, not UNC: {err}"
		);
	}

	/// A reader larger than the cap must be drained to EOF: the buffer
	/// stops at `MAX_CAPTURE_BYTES` but the read loop does not return
	/// early (which would close the pipe and SIGPIPE the child).
	#[test]
	fn capture_limit_detects_overflow_only_beyond_boundary() {
		for extra in [0, 1] {
			let mut buf = Vec::new();
			assert_eq!(
				read_capped(
					&mut std::io::repeat(0).take((MAX_CAPTURE_BYTES + extra) as u64),
					&mut buf,
					None,
				)
				.unwrap(),
				extra != 0
			);
		}
	}
	#[cfg(unix)]
	#[test]
	fn truncated_marker_logs_are_flagged_even_on_clean_exit() {
		for label in ["scene", "loudness"] {
			let child = std::process::Command::new("sh")
				.args([
					"-c",
					"echo marker >&2; head -c 9000000 /dev/zero >&2; echo Summary >&2",
				])
				.stdout(Stdio::piped())
				.stderr(Stdio::piped())
				.spawn()
				.unwrap();
			// The cut is not a wait failure any more: it travels as a
			// flag so the caller can say "truncated" instead of losing
			// the distinction between "held open" and "cut at the cap".
			let output = wait_bounded(child, Duration::from_secs(5), label, label, None)
				.expect("a clean exit with a cut stream must not fail the wait");
			assert!(output.status.success(), "{label} exits 0");
			assert!(
				output.stderr_truncated,
				"{label}: the 9 MiB stderr past the cap must be flagged"
			);
			assert!(!output.stdout_truncated, "{label}: stdout was empty");
		}
	}

	/// Over-cap output on a clean exit: the call succeeds, the flag is
	/// set, and the buffer stops exactly at the cap.
	#[cfg(unix)]
	#[test]
	fn over_cap_output_is_flagged_not_failed() {
		let child = std::process::Command::new("sh")
			.arg("-c")
			// 9 MiB of stdout, just past the 8 MiB cap; exits 0.
			.arg("head -c 9000000 /dev/zero | tr '\\0' a")
			.stdout(Stdio::piped())
			.stderr(Stdio::piped())
			.spawn()
			.expect("spawn sh");
		let output = wait_bounded(child, Duration::from_secs(10), "cap", "cap", None)
			.expect("truncation must not fail the wait");
		assert!(output.status.success());
		assert!(output.stdout_truncated, "stdout cap must be flagged");
		assert!(!output.stderr_truncated, "empty stderr is not truncated");
		assert_eq!(output.stdout.len(), MAX_CAPTURE_BYTES, "capped exactly");
	}

	/// `run_checked` refuses a truncated stderr with an explicit
	/// "truncated" message (the analysis log would be incomplete).
	#[test]
	fn run_checked_refuses_a_truncated_stderr() {
		let mut cap = Capture {
			code: Some(0),
			out: String::new(),
			err: String::new(),
			truncated: false,
			stderr_truncated: false,
		};
		check_stderr_truncation(&cap, "analysis.loudness").expect("intact stderr passes");
		cap.stderr_truncated = true;
		cap.truncated = true;
		let err = check_stderr_truncation(&cap, "analysis.loudness").expect_err("cut log fails");
		assert_eq!(err.code, crate::error::CODE_BACKEND);
		assert!(
			err.message.contains("truncated"),
			"the message must say truncated: {}",
			err.message
		);
	}
	#[test]
	fn read_capped_drains_to_eof_and_caps_cleanly() {
		let big = vec![b'x'; MAX_CAPTURE_BYTES + 4096];
		let mut cursor = std::io::Cursor::new(big);
		let mut buf = Vec::new();
		read_capped(&mut cursor, &mut buf, None).expect("drain");
		assert_eq!(
			buf.len(),
			MAX_CAPTURE_BYTES,
			"buffer must stop exactly at the cap"
		);
		// The cursor was consumed to EOF, not stopped at the cap.
		assert_eq!(
			cursor.position() as usize,
			MAX_CAPTURE_BYTES + 4096,
			"reader must be drained past the cap"
		);
	}

	/// A silent non-blocking pipe (no data, no EOF — a descendant holds
	/// the write end) ends at the deadline instead of blocking forever:
	/// this is the bounded exit wait_bounded wires in for its readers.
	#[cfg(unix)]
	#[test]
	fn read_capped_honors_its_deadline_on_a_silent_pipe() {
		let (mut reader, _writer) = std::io::pipe().expect("pipe");
		use std::os::unix::io::AsRawFd;
		unsafe {
			libc::fcntl(reader.as_raw_fd(), libc::F_SETFL, libc::O_NONBLOCK);
		}
		let mut buf = Vec::new();
		let started = Instant::now();
		let err = read_capped(
			&mut reader,
			&mut buf,
			Some(Instant::now() + Duration::from_millis(120)),
		)
		.expect_err("no data, no EOF: the deadline must end the read");
		assert_eq!(err.kind(), std::io::ErrorKind::TimedOut);
		assert!(
			started.elapsed() < Duration::from_secs(2),
			"the read must end near the deadline, not hang"
		);
		assert!(buf.is_empty(), "no bytes arrived");
	}

	/// End-to-end: a child that writes far past the cap exits normally
	/// (status 0), not killed by SIGPIPE from an abandoned pipe.
	/// Unix-only: it spawns `sh` and reads `/dev/zero`.
	#[cfg(unix)]
	#[test]
	fn huge_child_output_exits_cleanly() {
		let mut child = std::process::Command::new("sh")
			.arg("-c")
			// 12 MiB of stdout, well past the 8 MiB cap.
			.arg("head -c 12582912 /dev/zero | tr '\\0' a")
			.stdout(std::process::Stdio::piped())
			.stderr(std::process::Stdio::null())
			.spawn()
			.expect("spawn sh");
		let mut pipe = child.stdout.take().expect("stdout piped");
		let mut buf = Vec::new();
		read_capped(&mut pipe, &mut buf, None).expect("drain");
		let status = child.wait().expect("wait");
		assert_eq!(status.code(), Some(0), "child must exit 0, not SIGPIPE");
		assert_eq!(buf.len(), MAX_CAPTURE_BYTES, "buffer capped at MAX");
	}
	/// A descendant that outlives the child must not hang the wait: the
	/// `sh` exits immediately while its backgrounded `sleep 3` keeps the
	/// stdout pipe open, so an unbounded join on the reader would block
	/// for the full 3 s. `wait_bounded` returns on the child's status
	/// plus its 750 ms collection grace — well under the sleep. The
	/// output assertion stays out of this test: with the pipe still
	/// open, EOF never arrives inside the grace window, so the child's
	/// bytes may not have reached the channel yet — normal-path output
	/// collection (child closes the pipe, EOF arrives) is covered by
	/// `huge_child_output_exits_cleanly`.
	#[cfg(unix)]
	#[test]
	fn wait_bounded_does_not_hang_on_a_descendant_holding_the_pipe() {
		let child = std::process::Command::new("sh")
			.arg("-c")
			.arg("sleep 3 & echo READY")
			.stdout(std::process::Stdio::piped())
			.stderr(std::process::Stdio::piped())
			.spawn()
			.expect("spawn sh");
		let started = Instant::now();
		let output = wait_bounded(child, Duration::from_secs(2), "probe", "test", None);
		let elapsed = started.elapsed();
		// Far below the descendant's 3 s: the wait must be bounded by
		// the grace window, never by the pipe holder's lifetime.
		assert!(
			elapsed < Duration::from_millis(2500),
			"wait_bounded took {elapsed:?} — an unbounded join would block ~3s"
		);
		assert!(
			output.is_err(),
			"missing EOF must not be reported as complete"
		);
	}

	/// Windows counterpart of the `sh` test: PowerShell writes 12 MiB of
	/// stdout, so the drain must reach EOF and the child exit cleanly
	/// (Windows has no SIGPIPE; a closed pipe surfaces as a write error
	/// in the child instead).
	#[cfg(windows)]
	#[test]
	fn huge_child_output_exits_cleanly_windows() {
		let mut child = std::process::Command::new("powershell")
			.args([
				"-NoProfile",
				"-NonInteractive",
				"-Command",
				"$o=[Console]::OpenStandardOutput();$b=New-Object byte[] 1048576;for($i=0;$i -lt 12;$i++){$o.Write($b,0,$b.Length)}",
			])
			.stdout(std::process::Stdio::piped())
			.stderr(std::process::Stdio::null())
			.spawn()
			.expect("spawn powershell");
		let mut pipe = child.stdout.take().expect("stdout piped");
		let mut buf = Vec::new();
		read_capped(&mut pipe, &mut buf, None).expect("drain");
		let status = child.wait().expect("wait");
		assert!(status.success(), "child must exit 0: {status:?}");
		assert_eq!(buf.len(), MAX_CAPTURE_BYTES, "buffer capped at MAX");
	}
}
