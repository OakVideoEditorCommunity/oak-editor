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

/// Input-file gate: exists, is a regular file, is readable.
pub fn check_input(src: &str) -> Result<(), ToolError> {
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

/// Captured result of one ffmpeg run: exit status, stdout, stderr.
pub struct Capture {
	/// Process exit code (`None` when killed by a signal).
	pub code: Option<i32>,
	/// Everything ffmpeg wrote to stdout.
	pub out: String,
	/// Everything ffmpeg wrote to stderr (the log channel the filters log to).
	pub err: String,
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
	// shell metacharacters stay inert data.
	for arg in args {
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
	let (tx, rx) = std::sync::mpsc::channel();
	let out_tx = tx.clone();
	std::thread::spawn(move || {
		let mut buf = Vec::new();
		if let Some(pipe) = stdout.as_mut() {
			let _ = read_capped(pipe, &mut buf);
		}
		let _ = out_tx.send((false, buf));
	});
	let err_tx = tx.clone();
	std::thread::spawn(move || {
		let mut buf = Vec::new();
		if let Some(pipe) = stderr.as_mut() {
			let _ = read_capped(pipe, &mut buf);
		}
		let _ = err_tx.send((true, buf));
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
	let grace = Instant::now() + Duration::from_millis(750);
	while (out.is_none() || err.is_none()) && Instant::now() < grace {
		match rx.recv_timeout(grace.saturating_duration_since(Instant::now())) {
			Ok((true, buf)) => err = Some(buf),
			Ok((false, buf)) => out = Some(buf),
			Err(_) => break,
		}
	}
	let stdout = out.unwrap_or_default();
	let stderr = err.unwrap_or_default();
	Ok(BoundedOutput {
		status,
		stdout: String::from_utf8_lossy(&stdout).into_owned(),
		stderr: String::from_utf8_lossy(&stderr).into_owned(),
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
fn read_capped<R: Read>(reader: &mut R, buf: &mut Vec<u8>) -> std::io::Result<()> {
	let mut chunk = [0u8; 8192];
	loop {
		let n = reader.read(&mut chunk)?;
		if n == 0 {
			break;
		}
		// Only the bytes that still fit are kept; the rest is drained.
		let take = n.min(MAX_CAPTURE_BYTES.saturating_sub(buf.len()));
		buf.extend_from_slice(&chunk[..take]);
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
	let mut cmd = Command::new("ffprobe");
	cmd.args([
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
	]);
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

	/// A reader larger than the cap must be drained to EOF: the buffer
	/// stops at `MAX_CAPTURE_BYTES` but the read loop does not return
	/// early (which would close the pipe and SIGPIPE the child).
	#[test]
	fn read_capped_drains_to_eof_and_caps_cleanly() {
		let big = vec![b'x'; MAX_CAPTURE_BYTES + 4096];
		let mut cursor = std::io::Cursor::new(big);
		let mut buf = Vec::new();
		read_capped(&mut cursor, &mut buf).expect("drain");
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
		read_capped(&mut pipe, &mut buf).expect("drain");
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
		let output = wait_bounded(child, Duration::from_secs(2), "probe", "test", None)
			.expect("the sh itself exits at once: no timeout");
		let elapsed = started.elapsed();
		// Far below the descendant's 3 s: the wait must be bounded by
		// the grace window, never by the pipe holder's lifetime.
		assert!(
			elapsed < Duration::from_millis(2500),
			"wait_bounded took {elapsed:?} — an unbounded join would block ~3s"
		);
		assert!(output.status.success(), "status: {:?}", output.status);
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
		read_capped(&mut pipe, &mut buf).expect("drain");
		let status = child.wait().expect("wait");
		assert!(status.success(), "child must exit 0: {status:?}");
		assert_eq!(buf.len(), MAX_CAPTURE_BYTES, "buffer capped at MAX");
	}
}
