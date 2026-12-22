//! OpenAI-compatible chat-completions client.
//!
//! The protocol surface is deliberately small: one request shape, one
//! response shape, one error enum. [`LlmClient`] is the seam every test
//! injects a scripted mock through, so the agent loop never needs a network.

use oak_ai_tools::schema::SchemaRegistry;
use serde_json::{Value, json};
use std::time;
use ureq::Agent;

use super::config::AiConfig;

/// A chat message in wire shape (`role` + whichever optional block the
/// role needs).
#[derive(Debug, Clone, PartialEq)]
pub struct ChatMessage {
	pub role: String,
	pub content: Option<String>,
	/// `assistant` messages that asked for tool calls.
	pub tool_calls: Vec<ToolCall>,
	/// `tool` messages: which call this result answers.
	pub tool_call_id: Option<String>,
}

impl ChatMessage {
	pub fn system(text: impl Into<String>) -> Self {
		Self {
			role: "system".into(),
			content: Some(text.into()),
			tool_calls: Vec::new(),
			tool_call_id: None,
		}
	}

	pub fn user(text: impl Into<String>) -> Self {
		Self {
			role: "user".into(),
			content: Some(text.into()),
			tool_calls: Vec::new(),
			tool_call_id: None,
		}
	}

	pub fn assistant(text: Option<String>, tool_calls: Vec<ToolCall>) -> Self {
		Self {
			role: "assistant".into(),
			content: text,
			tool_calls,
			tool_call_id: None,
		}
	}

	pub fn tool_result(tool_call_id: impl Into<String>, payload: &Value) -> Self {
		Self {
			role: "tool".into(),
			// Tool results are always a JSON string on the wire; the model
			// reads them as text.
			content: Some(payload.to_string()),
			tool_calls: Vec::new(),
			tool_call_id: Some(tool_call_id.into()),
		}
	}

	/// The openai-completions message object.
	pub fn to_wire(&self) -> Value {
		let mut msg = json!({ "role": self.role });
		if let Some(content) = &self.content {
			msg["content"] = json!(content);
		}
		if !self.tool_calls.is_empty() {
			msg["tool_calls"] = Value::Array(
				self.tool_calls
					.iter()
					.map(|tc| {
						json!({
							"id": tc.id,
							"type": "function",
							"function": {
								"name": tc.name,
								// Arguments are a JSON *string* in the protocol.
								"arguments": tc.arguments.to_string(),
							}
						})
					})
					.collect(),
			);
		}
		if let Some(id) = &self.tool_call_id {
			msg["tool_call_id"] = json!(id);
		}
		msg
	}
}

/// One tool call requested by the model.
#[derive(Debug, Clone, PartialEq)]
pub struct ToolCall {
	pub id: String,
	pub name: String,
	/// Parsed arguments (already `Value`; a malformed JSON object becomes
	/// `Value::Null` and is rejected later by schema validation).
	pub arguments: Value,
}

/// One assistant turn as returned by the API.
#[derive(Debug, Clone, PartialEq, Default)]
pub struct ChatResponse {
	pub content: Option<String>,
	pub tool_calls: Vec<ToolCall>,
	pub finish_reason: Option<String>,
}

/// A single `chat/completions` call.
#[derive(Debug, Clone)]
pub struct ChatRequest<'a> {
	pub model: &'a str,
	pub messages: &'a [ChatMessage],
	/// Openai `tools` array (from [`openai_tools`]).
	pub tools: &'a [Value],
}

/// Structured client failure. No variant carries the key; HTTP errors keep
/// the URL but never the `Authorization` header.
#[derive(Debug, Clone, PartialEq, thiserror::Error)]
pub enum LlmError {
	/// Configuration is missing (propagated from [`crate::ai::config`]).
	#[error("AI backend is not configured")]
	NotConfigured,
	/// Transport-level failure (DNS, TLS, timeout…).
	#[error("AI request failed: {0}")]
	Http(String),
	/// Non-2xx response with a readable body, plus the provider's own
	/// account of the failure (`error.code` / `error.type` / message),
	/// capped and redacted when the body was read.
	#[error("AI API returned {status}: {message}")]
	Api {
		status: u16,
		message: String,
		provider: ProviderError,
	},
	/// The call ran out of time; `phase` says which budget fired, and
	/// `secs` is the budget that was actually in force — so a timeout
	/// that is really a misconfiguration is visible in the log instead of
	/// reading like a slow provider.
	#[error(
		"AI request timed out during the {} phase ({}s budget)",
		phase_name(*.0),
		.1
	)]
	Timeout(TimeoutPhase, u64),
	/// The response body was not the documented shape.
	///
	/// The shape is not the network's doing, so a parse failure does not
	/// get the network log line — `display()` returns the diagnostic
	/// text, which the transport failure path (and only that path)
	/// logs.
	#[error("AI response was not understood: {0}")]
	Parse(String),
	/// The response body exceeded the size cap — refused before it could
	/// exhaust memory (an unbounded read of an untrusted body is a DoS).
	#[error("AI response exceeded the {limit} byte limit")]
	TooLarge { limit: u64 },
	/// The run is on the mock backend (`OAK_AI_BACKEND=mock`), which never
	/// consults the model. Reporting this as [`LlmError::Http`] would tell
	/// the operator the network failed when no request was ever made.
	#[error("AI backend is running in mock mode; the model was not consulted")]
	Mock,
}

/// Which segment of the exchange ran out of time. Names the budget that
/// fired, not a guess: `connect` is the socket setup, `read` is one
/// read from the wire, `total` is the whole call.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum TimeoutPhase {
	Connect,
	Read,
	Total,
}

/// The lowercase name of a phase, as the error text uses it.
fn phase_name(phase: TimeoutPhase) -> &'static str {
	match phase {
		TimeoutPhase::Connect => "connect",
		TimeoutPhase::Read => "read",
		TimeoutPhase::Total => "total",
	}
}

/// The budget in force for one [`UreqClient`], in seconds.
///
/// The defaults came off a real run: a multi-turn tool task on a slow
/// machine was cut at the 60s wall in round four, so the whole call gets
/// 180s and a single read 60s (first token and long bodies both live
/// there). `OAK_AI_TIMEOUT_SECS` and `OAK_AI_TIMEOUT_READ_SECS` override
/// them; an unusable value falls back to the default and says so in the
/// log rather than failing to start.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct Timeouts {
	pub global: u64,
	pub connect: u64,
	pub read: u64,
}

impl Default for Timeouts {
	fn default() -> Self {
		Self {
			global: 180,
			connect: 10,
			read: 60,
		}
	}
}

/// Reads `OAK_AI_TIMEOUT_SECS` / `OAK_AI_TIMEOUT_READ_SECS` over
/// [`Timeouts::default`], warning (never panicking) about anything that
/// is not a positive number of seconds.
pub fn timeouts_from_env() -> Timeouts {
	Timeouts::from_reader(|name| std::env::var(name).ok())
}

/// Parses one override: either the seconds to use, or the single reason
/// it was refused.
///
/// Kept pure so the two failure paths — not a number, and out of range —
/// are separately assertable without capturing log output (the project
/// has no log capture facility, and none is worth adding for this).
fn parse_timeout_value(raw: &str) -> Result<u64, &'static str> {
	let trimmed = raw.trim();
	let secs: u64 = trimmed
		.parse()
		.map_err(|_| "is not a positive number of seconds")?;
	// `Duration::from_secs` accepts any `u64`, but a budget of 584 billion
	// years is a misconfiguration, not a setting — and ureq's behaviour at
	// that extreme is untested. Cap it at a day so a typo cannot hang a
	// request forever.
	if (1..=MAX_TIMEOUT_SECS).contains(&secs) {
		Ok(secs)
	} else if secs == 0 {
		Err("is not a positive number of seconds")
	} else {
		Err("is out of range (1..=86400 seconds)")
	}
}

impl Timeouts {
	/// Resolves the same settings from any source, so tests do not have to
	/// mutate process-wide environment.
	fn from_reader(read: impl Fn(&str) -> Option<String>) -> Self {
		let mut out = Self::default();
		for slot in [Slot::Global, Slot::Read] {
			let name = slot.var();
			let Some(raw) = read(name) else { continue };
			// One parse, one verdict: a value either resolves or produces
			// exactly one warning — never both, and never the wrong one
			// (a rejected `86401` is a positive number, so it must not be
			// reported as "not a positive number of seconds").
			match parse_timeout_value(&raw) {
				Ok(secs) => slot.store(&mut out, secs),
				Err(reason) => log::warn!(
					"{name}={raw:?} {reason}; using the default ({})s",
					slot.fallback(out)
				),
			}
		}
		out
	}

	/// The budget the given phase reports in an error line.
	pub fn budget_for(self, phase: TimeoutPhase) -> u64 {
		match phase {
			TimeoutPhase::Connect => self.connect,
			TimeoutPhase::Read => self.read,
			TimeoutPhase::Total => self.global,
		}
	}
}

/// The largest budget an env override may set, in seconds (24h).
///
/// Anything above this is treated as a typo and falls back to the default
/// with a warning: `Duration::from_secs` would happily accept it, and a
/// request that can wait a day is worse than one that fails fast.
const MAX_TIMEOUT_SECS: u64 = 86_400;

/// Which segment the env override targets, and the variable that carries
/// it — the name travels with the slot so a rejection can say exactly
/// which setting it refused.
#[derive(Clone, Copy)]
enum Slot {
	Global,
	Read,
}

impl Slot {
	/// The environment variable this slot reads from.
	fn var(self) -> &'static str {
		match self {
			Self::Global => "OAK_AI_TIMEOUT_SECS",
			Self::Read => "OAK_AI_TIMEOUT_READ_SECS",
		}
	}

	/// The default this slot falls back to, from the budget in force.
	fn fallback(self, timeouts: Timeouts) -> u64 {
		match self {
			Self::Global => timeouts.global,
			Self::Read => timeouts.read,
		}
	}

	/// Writes a resolved value back into the budget.
	fn store(self, timeouts: &mut Timeouts, secs: u64) {
		match self {
			Self::Global => timeouts.global = secs,
			Self::Read => timeouts.read = secs,
		}
	}
}

/// Which segment ran out of time, named as the wire reports it.
///
/// ureq raises one `Timeout` per budget; the phase a caller can act on
/// is derived from that, so a stuck connect and a stuck body read are
/// never reported as the same opaque failure.
pub fn timeout_phase(t: ureq::Timeout) -> TimeoutPhase {
	match t {
		ureq::Timeout::Connect | ureq::Timeout::Resolve => TimeoutPhase::Connect,
		ureq::Timeout::PerRead | ureq::Timeout::RecvBody | ureq::Timeout::RecvResponse => {
			TimeoutPhase::Read
		}
		_ => TimeoutPhase::Total,
	}
}

/// The phase as its stable code suffix (`CONNECT`, `READ`, `TOTAL`) —
/// part of [`LlmError::code`], which the panel maps to an i18n key.
pub fn timeout_phase_suffix(phase: TimeoutPhase) -> &'static str {
	match phase {
		TimeoutPhase::Connect => "CONNECT",
		TimeoutPhase::Read => "READ",
		TimeoutPhase::Total => "TOTAL",
	}
}

/// What the provider said about a failed call: its `error.code` /
/// `error.type` and message, each capped and redacted before they are
/// ever stored, logged or shown.
#[derive(Debug, Clone, Default, PartialEq, Eq)]
pub struct ProviderError {
	pub code: Option<String>,
	pub kind: Option<String>,
	pub message: String,
}

/// Hard cap on one model response body. A hostile or looping endpoint must
/// not be able to OOM the client by returning an unbounded body.
const MAX_RESPONSE_BYTES: u64 = 8 * 1024 * 1024; // 8 MiB

/// Cap on one provider-supplied field kept for diagnostics. Bigger
/// providers send whole request objects in `error`; none of that belongs
/// in a status line or a log line.
const MAX_PROVIDER_FIELD: usize = 512;

/// Replace the exact credential this client presented, wherever it
/// appears in provider-supplied text.
///
/// The client is the only party that knows the key, so this is the one
/// redaction that cannot miss: a provider is free to echo it back in any
/// shape at all — a bare 51-character token in a JSON field with no
/// prefix, a sentence, a hint — and no pattern list can anticipate that.
/// An empty key would make every position a match, so it is skipped.
fn redact_exact(text: &str, key: &str) -> String {
	if key.is_empty() {
		return text.to_string();
	}
	text.replace(key, "[REDACTED]")
}

/// Replace credential-shaped text wherever it appears in provider-supplied
/// text, when the exact credential is unknown.
///
/// A 401 body often echoes the presented credential, and the body of an
/// error is exactly what gets logged. This is the second layer behind
/// [`redact_exact`]: patterns can only ever catch the shapes we thought
/// of, so the redactor also recognises key-like tokens outright — any
/// `sk-…` run, `Bearer`/`token=`/`api[_-]key=` prefixes, and credential
/// JSON fields (`"key"`, `"token"`, `"secret"`…) whose value is a single
/// token — with the remainder capped at [`CREDENTIAL_SCAN_MAX`].
fn redact(text: &str) -> String {
	const CREDENTIAL_SCAN_MAX: usize = 80;
	/// Where a credential-shaped run starts, and whether the run itself is
	/// already part of the output (a `"Bearer "` prefix stays; a `"key"`
	/// field name stays, only its value goes).
	#[derive(Clone, Copy)]
	struct Hit {
		idx: usize,
		run: usize,
	}
	let mut out = String::with_capacity(text.len());
	let mut rest = text;
	'outer: while !rest.is_empty() {
		let sk = rest.find("sk-").map(|idx| Hit { idx, run: 3 });
		let bearer = rest.find("Bearer ").map(|idx| Hit { idx, run: 7 });
		let bearer = bearer.or_else(|| rest.find("bearer ").map(|idx| Hit { idx, run: 7 }));
		let api_key = ["api_key=", "api-key=", "api_key: ", "api-key: "]
			.iter()
			.filter_map(|pat| {
				rest.find(pat).map(|idx| Hit {
					idx,
					run: pat.len(),
				})
			})
			.min_by_key(|hit| hit.idx);
		let json_field = [
			"\"key\"",
			"\"token\"",
			"\"secret\"",
			"\"api_key\"",
			"\"api-key\"",
		]
		.iter()
		.filter_map(|field| {
			let at = rest.find(*field)?;
			// The scan starts *after* the field name — the name itself
			// (`"key"`, `"token"`…) is not a credential and must stay —
			// and past the colon, the whitespace and the opening quote, so
			// it begins on the value.
			let after = at + field.len();
			let colon = rest[after..].find(':')?;
			let value = after + colon + 1;
			let after_ws = rest[value..].trim_start();
			// A quoted value: skip the opening quote so the scan begins on
			// the credential rather than on `"`.
			let after_quote = after_ws.strip_prefix('"').unwrap_or(after_ws);
			let value_start = value + (rest[value..].len() - after_quote.len());
			Some(Hit {
				idx: value_start,
				run: 0,
			})
		})
		.min_by_key(|hit| hit.idx);
		let hit = [sk, bearer, api_key, json_field]
			.into_iter()
			.flatten()
			.min_by_key(|hit| hit.idx);
		let Some(hit) = hit else {
			out.push_str(rest);
			break;
		};
		// Everything up to the run stays, the run itself stays when it is
		// a prefix rather than a credential, and only the credential —
		// the run plus the token-shaped remainder, capped — becomes
		// `[REDACTED]`.
		out.push_str(&rest[..hit.idx]);
		let tail = &rest[hit.idx + hit.run..];
		out.push_str(&rest[hit.idx..hit.idx + hit.run]);
		// The run ends at the first character that is not token-shaped.
		// `is_alphanumeric()` matches multi-byte UTF-8 (CJK, accented),
		// so the end is the byte *after* the last kept character
		// (`pos + c.len_utf8()`), never `pos + 1` — that would land
		// inside a multi-byte character and panic on the slice below.
		let stop = tail
			.char_indices()
			.take_while(|(_, c)| c.is_alphanumeric() || matches!(c, '-' | '_'))
			.map(|(pos, c)| pos + c.len_utf8())
			.last()
			.unwrap_or(0);
		// The scan cap is a byte count: step it back to a char boundary
		// (the same rule [`truncate`] uses) so capping a run of
		// multi-byte characters can never slice mid-character.
		let mut keep = stop.min(CREDENTIAL_SCAN_MAX);
		while keep > 0 && !tail.is_char_boundary(keep) {
			keep -= 1;
		}
		out.push_str("[REDACTED]");
		rest = &tail[keep..];
		continue 'outer;
	}
	out
}

/// Cap a provider field at [`MAX_PROVIDER_FIELD`] bytes without
/// splitting a character, then redact.
///
/// The cap comes first on purpose: a response body may be the full
/// 8 MiB the transport allows, and scanning (let alone copying) it for
/// credentials would be work nobody asked for — the first
/// [`MAX_PROVIDER_FIELD`] bytes are all that ever reach a status line,
/// a log line or an error field.
fn cap_field(text: &str) -> String {
	redact(&truncate(text, MAX_PROVIDER_FIELD))
}

/// [`cap_field`] with the exact credential this client presented, so a
/// key echoed verbatim by the provider is removed before anything is
/// stored, logged or shown.
///
/// Both layers run: the exact replacement first (only this client knows
/// the credential, so nothing catches it better), then the pattern scan —
/// a 401 body may echo a *different* `sk-…` token, one from a proxy or an
/// upstream, and the exact match cannot see that one.
///
/// The window is cut at [`MAX_PROVIDER_FIELD`] **plus** the key length
/// before anything is redacted: a key that straddles the boundary would
/// otherwise have its first half kept by the cap and its second half
/// removed by the replacement, leaving half a credential behind. The
/// redaction never grows the text, so the final cap can only shorten it.
fn cap_field_keyed(text: &str, key: &str) -> String {
	let window = MAX_PROVIDER_FIELD + key.len();
	// The final cap runs on the redacted text: the marker is longer than
	// the 11 bytes a `sk-…` head costs, so capping first could push the
	// result over the limit that `MAX_PROVIDER_FIELD` exists to enforce.
	truncate(
		&redact(&redact_exact(&truncate(text, window), key)),
		MAX_PROVIDER_FIELD,
	)
}

/// Pull the provider's own account of the failure out of the body: the
/// documented `{"error": {...}}` shape first, then the flat OpenAI-style
/// keys, then the body itself. Nothing is kept verbatim — [`cap_field`]
/// redacts and truncates every field on the way in.
///
/// [`provider_error_from_keyed`] with no credential to strip — the form
/// the unit tests use, where no client key exists to echo.
#[cfg(test)]
pub(crate) fn provider_error_from(text: &str) -> ProviderError {
	provider_error_from_keyed(text, "")
}

pub(crate) fn provider_error_from_keyed(text: &str, api_key: &str) -> ProviderError {
	let mut out = ProviderError::default();
	if let Ok(value) = serde_json::from_str::<Value>(text) {
		let error = value.get("error").unwrap_or(&value);
		let field = |key: &str| {
			error
				.get(key)
				.and_then(Value::as_str)
				.filter(|s| !s.is_empty())
				.map(|s| cap_field_keyed(s, api_key))
		};
		out.code = field("code");
		out.kind = field("type");
		out.message = field("message").unwrap_or_else(|| cap_field_keyed(text, api_key));
	} else {
		out.message = cap_field_keyed(text, api_key);
	}
	out
}

/// A line worth reading when a call fails: code, status and the
/// provider's (capped, redacted) account, all in one place.
pub fn diagnostic(err: &LlmError) -> String {
	match err {
		LlmError::NotConfigured => "AI_NOT_CONFIGURED".into(),
		LlmError::Http(message) => format!("AI_HTTP_ERROR {message}"),
		LlmError::Api {
			status,
			message,
			provider,
		} => format!(
			"AI_API_ERROR status={status} body={message} provider_code={} provider_type={} provider_message={}",
			provider.code.as_deref().unwrap_or("-"),
			provider.kind.as_deref().unwrap_or("-"),
			provider.message
		),
		LlmError::Parse(message) => format!("AI_BAD_RESPONSE {message}"),
		LlmError::TooLarge { limit } => format!("AI_RESPONSE_TOO_LARGE limit={limit}"),
		LlmError::Mock => "AI_MOCK_BACKEND mock mode: no request was made".into(),
		LlmError::Timeout(phase, secs) => format!(
			"AI_TIMEOUT phase={} budget={}s",
			timeout_phase_suffix(*phase),
			secs
		),
	}
}

/// The diagnostic line, logged (at error level) and returned to the
/// caller. Logging here is what made a network failure visible at all:
/// without it the status bar was the only place the failure existed.
pub fn log_failure(err: &LlmError) -> String {
	let line = diagnostic(err);
	log::error!("AI request failed: {line}");
	line
}

impl LlmError {
	pub fn code(&self) -> &'static str {
		match self {
			Self::NotConfigured => "AI_NOT_CONFIGURED",
			Self::Http(_) => "AI_HTTP_ERROR",
			Self::Api { .. } => "AI_API_ERROR",
			Self::Parse(_) => "AI_BAD_RESPONSE",
			Self::TooLarge { .. } => "AI_RESPONSE_TOO_LARGE",
			Self::Mock => "AI_MOCK_BACKEND",
			Self::Timeout(phase, ..) => match phase {
				TimeoutPhase::Connect => "AI_TIMEOUT_CONNECT",
				TimeoutPhase::Read => "AI_TIMEOUT_READ",
				TimeoutPhase::Total => "AI_TIMEOUT_TOTAL",
			},
		}
	}

	/// One diagnostic line: code, status and the provider's own account.
	pub fn display(&self) -> String {
		diagnostic(self)
	}
}

/// The seam: anything that can answer one chat turn.
pub trait LlmClient {
	fn complete(&self, request: &ChatRequest<'_>) -> Result<ChatResponse, LlmError>;
}

/// Builds the openai `tools` array from the frozen 22-tool schema registry.
///
/// Each tool file is already a JSON Schema document; its `description`
/// moves into the function envelope and the rest becomes `parameters`.
pub fn openai_tools(registry: &SchemaRegistry) -> Vec<Value> {
	registry
		.names()
		.into_iter()
		.filter_map(|name| registry.get(name))
		.map(|tool| {
			let description = tool
				.schema
				.get("description")
				.and_then(Value::as_str)
				.unwrap_or_default()
				.to_string();
			let mut parameters = tool.schema.clone();
			if let Some(obj) = parameters.as_object_mut() {
				// These describe the file, not the argument object.
				obj.remove("name");
				obj.remove("description");
				obj.remove("$schema");
			}
			json!({
				"type": "function",
				"function": {
					"name": tool.name,
					"description": description,
					"parameters": parameters,
				}
			})
		})
		.collect()
}

/// Parses the documented response shape (`choices[0].message`).
pub fn parse_chat_response(body: &Value) -> Result<ChatResponse, LlmError> {
	let message = body
		.get("choices")
		.and_then(Value::as_array)
		.and_then(|choices| choices.first())
		.and_then(|choice| choice.get("message"))
		.ok_or_else(|| LlmError::Parse("missing choices[0].message".into()))?;

	let content = message
		.get("content")
		.and_then(Value::as_str)
		.map(str::to_string)
		.filter(|s| !s.is_empty());

	let tool_calls = message
		.get("tool_calls")
		.and_then(Value::as_array)
		.map(|calls| {
			calls
				.iter()
				.filter_map(|call| {
					let id = call.get("id")?.as_str()?.to_string();
					let function = call.get("function")?;
					let name = function.get("name")?.as_str()?.to_string();
					let raw = function
						.get("arguments")
						.and_then(Value::as_str)
						.unwrap_or("{}");
					let arguments = serde_json::from_str(raw).unwrap_or(Value::Null);
					Some(ToolCall {
						id,
						name,
						arguments,
					})
				})
				.collect()
		})
		.unwrap_or_default();

	let finish_reason = body
		.get("choices")
		.and_then(Value::as_array)
		.and_then(|choices| choices.first())
		.and_then(|choice| choice.get("finish_reason"))
		.and_then(Value::as_str)
		.map(str::to_string);

	Ok(ChatResponse {
		content,
		tool_calls,
		finish_reason,
	})
}

/// Blocking openai-completions client over [`ureq`] (already a dependency
/// for the update checker).
///
/// Never used in tests: the agent loop talks to [`LlmClient`], and tests
/// inject a scripted mock instead of a transport.
pub struct UreqClient {
	agent: ureq::Agent,
	base_url: String,
	model: String,
	/// The budgets in force, echoed into every timeout error.
	timeouts: Timeouts,
	/// Held only to be read into the Authorization header per request.
	#[allow(dead_code)]
	config: AiConfig,
}

impl UreqClient {
	pub fn new(config: AiConfig) -> Self {
		Self::with_timeouts(config, timeouts_from_env())
	}

	/// [`Self::new`] with the budgets spelled out, so a test — or a caller
	/// that already resolved them — does not depend on the environment.
	pub fn with_timeouts(config: AiConfig, timeouts: Timeouts) -> Self {
		// Explicit budgets per segment: a stuck connect and a stalled
		// body read must not collapse into one opaque wall, and the phase
		// that fired (with the budget in force) is what
		// [`LlmError::Timeout`] reports.
		let agent_config = Agent::config_builder()
			.timeout_global(Some(time::Duration::from_secs(timeouts.global)))
			.timeout_connect(Some(time::Duration::from_secs(timeouts.connect)))
			.timeout_per_read(Some(time::Duration::from_secs(timeouts.read)))
			.build();
		Self {
			agent: agent_config.into(),
			base_url: config.base_url.trim_end_matches('/').to_string(),
			model: config.model.clone(),
			config,
			timeouts,
		}
	}

	/// The model name this client sends (the agent keeps its own copy in
	/// the request; this is for diagnostics).
	pub fn model(&self) -> &str {
		&self.model
	}
}

impl LlmClient for UreqClient {
	fn complete(&self, request: &ChatRequest<'_>) -> Result<ChatResponse, LlmError> {
		let result = self.try_complete(request);
		if let Err(err) = &result {
			// Every failure leaves one diagnostic line behind — the e2e
			// repro showed a status bar with no log line to match it, and
			// a 200 whose body is not the documented shape
			// (`{"choices":[]}` → `AI_BAD_RESPONSE`) was the same blind
			// spot from the other side.
			log_failure(err);
		}
		result
	}
}

impl UreqClient {
	fn try_complete(&self, request: &ChatRequest<'_>) -> Result<ChatResponse, LlmError> {
		let url = format!("{}/chat/completions", self.base_url);
		let body = json!({
			"model": request.model,
			"messages": request.messages.iter().map(ChatMessage::to_wire).collect::<Vec<_>>(),
			"tools": request.tools,
			"stream": false,
		});
		let payload = serde_json::to_string(&body).map_err(|e| LlmError::Parse(e.to_string()))?;
		// One classification point for every transport failure: the phase
		// that ran out of time, or the underlying error, with its text
		// redacted — a 401 body may echo the presented bearer token.
		let key = self.config.api_key.as_str();
		let transport = |err: ureq::Error| match err {
			ureq::Error::Timeout(phase) => {
				let phase = timeout_phase(phase);
				LlmError::Timeout(phase, self.timeouts.budget_for(phase))
			}
			other => LlmError::Http(cap_field_keyed(&other.to_string(), key)),
		};
		let mut response = self
			.agent
			.post(&url)
			.header("authorization", &format!("Bearer {}", self.config.api_key))
			.header("content-type", "application/json")
			.send(payload)
			.map_err(transport)?;
		let status = response.status().as_u16();
		// Read the body under an explicit 8 MiB cap: an untrusted response
		// must never be able to exhaust memory. `with_config().limit()`
		// makes ureq stop at the cap and surface `BodyExceedsLimit`,
		// which we map to a structured error instead of an opaque Http.
		let text = match response
			.body_mut()
			.with_config()
			.limit(MAX_RESPONSE_BYTES)
			.lossy_utf8(true)
			.read_to_string()
		{
			Ok(text) => text,
			Err(ureq::Error::BodyExceedsLimit(limit)) => {
				return Err(LlmError::TooLarge { limit });
			}
			Err(ureq::Error::Timeout(phase)) => {
				let phase = timeout_phase(phase);
				return Err(LlmError::Timeout(phase, self.timeouts.budget_for(phase)));
			}
			Err(e) => return Err(transport(e)),
		};
		if !(200..300).contains(&status) {
			return Err(LlmError::Api {
				status,
				// Capped and redacted before it is stored: this string is
				// what the status bar, the log line and the bubble show.
				message: cap_field_keyed(&text, key),
				provider: provider_error_from_keyed(&text, key),
			});
		}
		let parsed: Value =
			serde_json::from_str(&text).map_err(|e| LlmError::Parse(e.to_string()))?;
		parse_chat_response(&parsed)
	}
}

fn truncate(s: &str, max: usize) -> String {
	if s.len() <= max {
		s.to_string()
	} else {
		let mut end = max;
		while !s.is_char_boundary(end) {
			end -= 1;
		}
		s[..end].to_string()
	}
}

#[cfg(test)]
mod tests {
	use super::*;

	/// The documented response shape, tool calls included.
	#[test]
	fn parses_tool_calls_and_content() {
		let body = json!({
			"choices": [{
				"message": {
					"content": null,
					"tool_calls": [{
						"id": "call_1",
						"type": "function",
						"function": {"name": "node.list_types", "arguments": "{}"}
					}]
				},
				"finish_reason": "tool_calls"
			}]
		});
		let resp = parse_chat_response(&body).expect("parses");
		assert_eq!(resp.tool_calls.len(), 1);
		assert_eq!(resp.tool_calls[0].name, "node.list_types");
		assert_eq!(resp.tool_calls[0].arguments, json!({}));
		assert_eq!(resp.finish_reason.as_deref(), Some("tool_calls"));
	}

	/// Malformed arguments degrade to `Null` (schema validation rejects
	/// them later) instead of failing the whole turn.
	#[test]
	fn malformed_arguments_become_null() {
		let body = json!({
			"choices": [{
				"message": {"tool_calls": [{
					"id": "c", "function": {"name": "x", "arguments": "{oops"}
				}]}
			}]
		});
		let resp = parse_chat_response(&body).expect("parses");
		assert_eq!(resp.tool_calls[0].arguments, Value::Null);
	}

	/// A body without `choices` is a structured parse error, not a panic.
	#[test]
	fn missing_choices_is_structured() {
		let err = parse_chat_response(&json!({"error": "quota"})).unwrap_err();
		assert_eq!(err.code(), "AI_BAD_RESPONSE");
	}

	/// A 500 whose body is the documented error shape: the status, the
	/// provider's own code/type/message and a capped body all survive
	/// into the error — that is what makes a failure diagnosable.
	#[test]
	fn a_500_keeps_status_and_a_capped_provider_message() {
		let body = json!({
			"error": {
				"code": "server_overloaded",
				"type": "server_error",
				"message": "the model is warming up"
			}
		})
		.to_string();
		let err = LlmError::Api {
			status: 500,
			message: cap_field(&body),
			provider: provider_error_from(&body),
		};
		assert_eq!(err.code(), "AI_API_ERROR");
		let LlmError::Api {
			status,
			message,
			provider,
		} = &err
		else {
			panic!("expected the Api variant: {err:?}");
		};
		assert_eq!(*status, 500, "the status must survive");
		assert_eq!(provider.code.as_deref(), Some("server_overloaded"));
		assert_eq!(provider.kind.as_deref(), Some("server_error"));
		assert!(
			provider.message.contains("the model is warming up"),
			"the provider message must survive: {}",
			provider.message
		);
		assert!(
			message.contains("server_overloaded"),
			"the raw body must be kept too: {message}"
		);
		assert!(
			diagnostic(&err).contains("status=500"),
			"{}",
			diagnostic(&err)
		);
	}

	/// A provider message far over the cap is truncated at a character
	/// boundary — a status line must never carry a whole request dump.
	#[test]
	fn a_huge_provider_message_is_capped() {
		let body = json!({
			"error": {"code": "too_long", "type": "server_error", "message": "x".repeat(4000)}
		})
		.to_string();
		let provider = provider_error_from(&body);
		assert_eq!(
			provider.message.len(),
			MAX_PROVIDER_FIELD,
			"the message must be capped at the field limit"
		);
		assert!(provider.message.starts_with("x"), "{}", provider.message);
	}

	/// The body of a 401 often echoes the credential that was presented;
	/// nothing derived from it may carry that token into the error, the
	/// log line or the status bar.
	#[test]
	fn a_response_body_never_leaks_the_key() {
		let fake_key = "sk-test-DEADBEEF-0123456789";
		let body = format!(
			r#"{{"error":{{"code":"invalid_api_key","type":"auth_error","message":"invalid key: {fake_key}"}},"detail":"echoed Bearer {fake_key} in a retry hint"}}"#
		);
		let raw_capped = cap_field(&body);
		assert!(
			!raw_capped.contains(fake_key),
			"the capped body leaked the key: {raw_capped}"
		);
		// The keyed path strips the credential outright, so the unkeyed
		// surfaces — the ones that cannot know the key — are what these
		// assertions hold to the redaction rules.
		// Built keyed, the way the client builds it: `self.config.api_key`
		// is known, so `redact_exact` has the credential to remove.
		let err = LlmError::Api {
			status: 401,
			message: cap_field_keyed(&body, fake_key),
			provider: provider_error_from_keyed(&body, fake_key),
		};
		let shown = diagnostic(&err);
		let logged = log_failure(&err);
		for surface in [shown.as_str(), logged.as_str(), err.to_string().as_str()] {
			assert!(
				!surface.contains(fake_key),
				"a surface leaked the key: {surface}"
			);
		}
		assert!(shown.contains("[REDACTED]"), "{shown}");
		// The unkeyed path cannot know the credential, so it is held to
		// the pattern layer alone: the `sk-`/`Bearer` shapes this body
		// uses must be caught without any key to search for.
		// Without any key to search for, the pattern layer alone must
		// still catch this body's `sk-…` and `Bearer …` shapes.
		let unkeyed = diagnostic(&LlmError::Api {
			status: 401,
			message: cap_field(&body),
			provider: ProviderError::default(),
		});
		assert!(
			!unkeyed.contains(fake_key),
			"the pattern layer leaked the key: {unkeyed}"
		);
		// The log line is the same string the panel shows; it must hold
		// to the same rule.
		let logged = log_failure(&err);
		assert!(
			!logged.contains(fake_key),
			"the log line leaked the key: {logged}"
		);
		assert!(shown.contains("[REDACTED]"), "{shown}");
		if let LlmError::Api {
			message, provider, ..
		} = &err
		{
			assert!(!message.contains(fake_key), "stored message leaked");
			assert!(!shown.contains(fake_key), "line leaked");
			assert!(!provider.message.contains(fake_key), "provider leaked");
			assert!(
				!provider
					.code
					.as_deref()
					.unwrap_or_default()
					.contains(fake_key)
			);
		}
		let LlmError::Http(raw) = LlmError::Http(cap_field(&body)) else {
			panic!("expected the Http variant");
		};
		assert!(!raw.contains(fake_key), "transport text leaked: {raw}");
	}

	/// Mock mode never reached the wire, so it must not be reported as an
	/// HTTP failure ("network request failed") — a distinct code, and a
	/// diagnostic line that says no request was made.
	#[test]
	fn mock_mode_has_its_own_code_and_never_claims_a_network_fault() {
		assert_eq!(LlmError::Mock.code(), "AI_MOCK_BACKEND");
		let line = diagnostic(&LlmError::Mock);
		assert!(line.starts_with("AI_MOCK_BACKEND"), "{line}");
		assert!(
			!line.starts_with("AI_HTTP_ERROR"),
			"mock mode must not read as a transport failure: {line}"
		);
		assert!(line.contains("no request was made"), "{line}");
	}

	/// Which segment ran out of time is what the caller acts on: a stuck
	/// connect and a stalled body read must not read the same.
	#[test]
	fn timeout_phases_map_to_their_own_codes() {
		assert_eq!(timeout_phase(ureq::Timeout::Connect), TimeoutPhase::Connect);
		assert_eq!(timeout_phase(ureq::Timeout::PerRead), TimeoutPhase::Read);
		assert_eq!(timeout_phase(ureq::Timeout::Global), TimeoutPhase::Total);
		assert_eq!(
			LlmError::Timeout(TimeoutPhase::Connect, 180).code(),
			"AI_TIMEOUT_CONNECT"
		);
		assert_eq!(
			LlmError::Timeout(TimeoutPhase::Read, 60).code(),
			"AI_TIMEOUT_READ"
		);
		assert_eq!(
			LlmError::Timeout(TimeoutPhase::Total, 180).code(),
			"AI_TIMEOUT_TOTAL"
		);
		let line = diagnostic(&LlmError::Timeout(TimeoutPhase::Read, 60));
		assert!(line.contains("phase=READ"), "{line}");
		assert!(
			LlmError::Timeout(TimeoutPhase::Connect, 180)
				.to_string()
				.contains("connect")
		);
	}

	/// A client configured enough to be constructed — the timeouts are the
	/// only thing these tests care about.
	fn test_config() -> AiConfig {
		AiConfig {
			api_key: "test-key".into(),
			base_url: "http://127.0.0.1:1".into(),
			model: "test-model".into(),
		}
	}

	/// The defaults a real run asked for: a whole call gets 180s, a single
	/// read 60s, and a connect stays short so a dead host fails fast.
	#[test]
	fn the_default_timeouts_are_180_10_and_60() {
		let defaults = Timeouts::default();
		assert_eq!(defaults.global, 180, "whole-call budget");
		assert_eq!(defaults.connect, 10, "connect budget");
		assert_eq!(defaults.read, 60, "per-read budget");
		let client = UreqClient::with_timeouts(test_config(), defaults);
		assert_eq!(
			client.timeouts, defaults,
			"the client keeps what it was given"
		);
	}

	/// The environment overrides the defaults, and anything that is not a
	/// positive number of seconds falls back instead of panicking.
	#[test]
	fn env_overrides_the_timeouts_and_bad_values_fall_back() {
		let set = |global: &str, read: &str| {
			Timeouts::from_reader(move |name| match name {
				"OAK_AI_TIMEOUT_SECS" => Some(global.to_string()),
				"OAK_AI_TIMEOUT_READ_SECS" => Some(read.to_string()),
				_ => None,
			})
		};
		let overridden = set("300", "90");
		assert_eq!(overridden.global, 300, "the override must win");
		assert_eq!(overridden.read, 90, "the read override must win");
		assert_eq!(overridden.connect, 10, "connect is not overridable");

		for bad in ["abc", "0", "", "  ", "-5", "12.5"] {
			let fallback = set(bad, bad);
			assert_eq!(
				fallback,
				Timeouts::default(),
				"{bad:?} must fall back, not panic and not win"
			);
		}
		// An unset variable is the default, too.
		let unset = Timeouts::from_reader(|_| None);
		assert_eq!(unset, Timeouts::default());
	}

	/// The two refusals are different verdicts: an out-of-range value is
	/// never reported as "not a positive number", and each value produces
	/// exactly one reason (the log line is built from it once).
	#[test]
	fn each_rejected_value_gets_one_accurate_reason() {
		// A number, but too big: out of range, not "not a positive number".
		let too_big = parse_timeout_value("86401").expect_err("must be refused");
		assert!(
			too_big.contains("out of range") && too_big.contains("86400"),
			"{too_big}"
		);
		assert!(!too_big.contains("positive"), "{too_big}");
		assert_eq!(
			parse_timeout_value(&u64::MAX.to_string()).unwrap_err(),
			too_big
		);

		// Not a number at all (and zero): the other verdict, once each.
		for bad in ["abc", "0", "", "  ", "-5", "12.5"] {
			let reason = parse_timeout_value(bad).expect_err("must be refused");
			assert!(
				reason.contains("not a positive number") && !reason.contains("out of range"),
				"{bad:?} → {reason}"
			);
		}
		// In range resolves, and resolves once.
		assert_eq!(parse_timeout_value("1"), Ok(1));
		assert_eq!(parse_timeout_value("86400"), Ok(MAX_TIMEOUT_SECS));
		assert_eq!(parse_timeout_value("  300  "), Ok(300));
	}

	/// A budget above the cap is a typo, not a setting: it falls back with
	/// a warning instead of handing ureq a deadline nobody meant.
	#[test]
	fn an_out_of_range_timeout_falls_back_and_the_edges_take_effect() {
		let one_var = |value: &str| {
			Timeouts::from_reader(move |name| match name {
				"OAK_AI_TIMEOUT_SECS" => Some(value.to_string()),
				_ => None,
			})
		};
		// Over the cap — including the largest number `u64` can hold.
		for over in [u64::MAX.to_string(), (MAX_TIMEOUT_SECS + 1).to_string()] {
			let fallback = one_var(&over);
			assert_eq!(
				fallback.global,
				Timeouts::default().global,
				"{over} must fall back to the default"
			);
			assert_eq!(fallback.read, Timeouts::default().read);
		}
		// Both edges of the cap are in range and take effect.
		assert_eq!(one_var("1").global, 1, "1s is legal");
		assert_eq!(
			one_var("86400").global,
			MAX_TIMEOUT_SECS,
			"the cap itself is legal"
		);
		assert_eq!(one_var("86400").global, 86_400);

		// The read budget is held to the same cap.
		let read_var = |value: &str| {
			Timeouts::from_reader(move |name| match name {
				"OAK_AI_TIMEOUT_READ_SECS" => Some(value.to_string()),
				_ => None,
			})
		};
		assert_eq!(
			read_var(&u64::MAX.to_string()).read,
			Timeouts::default().read
		);
		assert_eq!(read_var("86401").read, Timeouts::default().read);
		assert_eq!(read_var("86400").read, MAX_TIMEOUT_SECS);
	}

	/// A timeout names the budget that was in force, so the log line can
	/// tell a slow provider from a tight configuration.
	#[test]
	fn a_timeout_error_carries_the_phase_and_the_budget_in_force() {
		let timeouts = Timeouts::default();
		assert_eq!(timeouts.budget_for(TimeoutPhase::Total), 180);
		assert_eq!(timeouts.budget_for(TimeoutPhase::Read), 60);
		assert_eq!(timeouts.budget_for(TimeoutPhase::Connect), 10);

		let err = LlmError::Timeout(TimeoutPhase::Total, timeouts.global);
		let line = diagnostic(&err);
		assert!(line.contains("phase=TOTAL"), "{line}");
		assert!(line.contains("budget=180s"), "{line}");
		assert!(err.to_string().contains("180s budget"), "{err}");
		let err = LlmError::Timeout(TimeoutPhase::Read, timeouts.read);
		assert!(diagnostic(&err).contains("budget=60s"), "{err}");
		assert_eq!(err.code(), "AI_TIMEOUT_READ", "the code stays stable");
	}

	/// The real hazard: a provider echoes the key **verbatim**, with no
	/// prefix and no `Bearer`, in a nested JSON field. Only knowing the
	/// key the client presented can catch it — a pattern list never will.
	#[test]
	fn a_bare_key_echoed_by_the_provider_never_reaches_the_diagnostics() {
		let api_key = "a1B2c3D4e5F6g7H8i9J0k1L2m3N4o5P6q7R8s9T0u1V2w3X4y5Z";
		assert_eq!(
			api_key.len(),
			51,
			"the fixture must match the real key shape"
		);
		let body = json!({
			"error": {
				"code": "invalid_api_key",
				"message": format!("invalid key: {api_key}"),
				"detail": {"key": api_key},
				"request": {"token": api_key}
			}
		})
		.to_string();
		let err = LlmError::Api {
			status: 401,
			message: cap_field_keyed(&body, api_key),
			provider: provider_error_from_keyed(&body, api_key),
		};
		let line = log_failure(&err);
		for shown in [
			line.as_str(),
			diagnostic(&err).as_str(),
			err.to_string().as_str(),
		] {
			assert!(
				!shown.contains(api_key),
				"the bare key reached a diagnostic surface: {shown}"
			);
		}
		if let LlmError::Api {
			message, provider, ..
		} = &err
		{
			assert!(!message.contains(api_key), "stored message: {message}");
			assert!(
				!provider.message.contains(api_key),
				"provider message: {}",
				provider.message
			);
			assert!(
				provider.code.as_deref() == Some("invalid_api_key"),
				"the provider's own code must survive: {:?}",
				provider.code
			);
		}
		assert!(
			line.contains("[REDACTED]"),
			"the redaction must be visible in the line: {line}"
		);
	}

	/// The production path (`cap_field_keyed`) runs **both** layers: the
	/// exact replacement cannot see a token that belongs to someone else —
	/// a proxy or an upstream echoing *its* `sk-…` — so the pattern scan
	/// has to catch that one on its own.
	#[test]
	fn the_keyed_path_also_redacts_a_token_that_is_not_ours() {
		let our_key = "our-key-0000000000000000000000000000000000000000";
		let foreign = "sk-Upstream1234567890AbCdEfGhIjKlMnOpQrStUvWxYz";
		let body = format!(
			r#"{{"error":{{"code":"invalid_api_key","message":"upstream rejected {foreign}"}}}}"#
		);
		let line = cap_field_keyed(&body, our_key);
		assert!(
			!line.contains(foreign),
			"the pattern layer is dead in production: {line}"
		);
		assert!(line.contains("[REDACTED]"), "{line}");
		// Ours is gone too — the exact layer still runs.
		let echo = format!("the request carried {our_key}");
		let line = cap_field_keyed(&echo, our_key);
		assert!(!line.contains(our_key), "{line}");
		assert!(line.contains("[REDACTED]"), "{line}");
	}

	/// A key that straddles the cap must not be cut in half: the window is
	/// taken at `MAX_PROVIDER_FIELD + key.len()`, the key is removed whole,
	/// and only then is the text capped again.
	#[test]
	fn a_key_straddling_the_cap_is_removed_whole() {
		let key = "S1t2R3u4C5t6U7r8I9n0G11k12e13Y14s15t16r17i18n19g20x";
		assert_eq!(key.len(), 51, "the fixture must match the real key shape");
		let head = "x".repeat(500);
		let tail = "y".repeat(120);
		let body = format!("{head}{key}{tail}");
		let line = cap_field_keyed(&body, key);
		assert!(!line.contains(key), "half a key survived: {line}");
		assert!(
			!line.contains("S1t2R3u4C5"),
			"the first half of the key survived: {line}"
		);
		assert!(line.len() <= MAX_PROVIDER_FIELD, "{}", line.len());
	}

	/// The redactor covers the shapes a provider actually echoes the
	/// credential in.
	#[test]
	fn redaction_covers_bearer_and_query_forms() {
		let key = "sk-live-0123456789abcdef";
		let cases = [
			format!("Bearer {key} rejected"),
			format!("bearer {key} rejected"),
			format!("?api_key={key}&retry=1"),
			format!("header api-key: {key}"),
		];
		for case in cases {
			let redacted = cap_field(&case);
			assert!(
				!redacted.contains(key),
				"still present after redaction: {redacted}"
			);
			assert!(redacted.contains("[REDACTED]"), "{redacted}");
		}
		// A credential JSON field without any prefix: the value is the
		// credential, whatever it looks like.
		let bare = "{\"error\":{\"code\":\"x\",\"detail\":{\"key\":\"Abc123Def456Ghi789\"}}}";
		let redacted = cap_field(bare);
		// The credential must be gone; where the marker lands (before or
		// after the field name) is an implementation detail, so only the
		// absence of the value is asserted.
		assert!(!redacted.contains("Abc123Def456Ghi789"), "{redacted}");
		// Text with no credential in it is left alone.
		assert_eq!(cap_field("rate limited"), "rate limited");
	}

	/// [Crash] The redactor must never panic on non-ASCII text: the run
	/// end advances by `c.len_utf8()` (not `pos + 1`) and the 80-byte
	/// scan cap snaps back to a char boundary — both halves used to
	/// slice `&tail[keep..]` inside a multi-byte character. Each case
	/// below panicked before the fix (re-review 12-15 #1), so simply
	/// surviving is the behavioural assertion, plus keeping its job:
	/// still redacting.
	#[test]
	fn redaction_survives_non_ascii_char_boundaries() {
		// The run's last kept character is multi-byte: `pos + 1` landed
		// inside it (the reviewer's own `{"token":"过期"}` shape).
		for case in [
			"{\"token\":\"过期\"}",
			"Bearer 密钥rejected",
			"sk-日本語のトークン",
			"?api_key=café-abc123&retry=1",
		] {
			let redacted = cap_field(case);
			assert!(
				redacted.contains("[REDACTED]"),
				"must still redact, not just survive: {redacted}"
			);
		}
		// The scan cap (80 bytes) landing inside a multi-byte run: 60
		// CJK characters are 180 bytes, so `keep = 80` used to be
		// mid-character and the slice panicked.
		let long = format!("Bearer {}", "漢".repeat(60));
		let redacted = cap_field(&long);
		assert!(redacted.contains("[REDACTED]"), "{redacted}");
		assert!(
			redacted.len() <= long.len() + 32,
			"the marker may only add its own length: {}",
			redacted.len()
		);
	}

	/// The frozen registry converts to a 22-entry openai tools array with
	/// each function named after its tool.
	#[test]
	fn openai_tools_covers_the_frozen_registry() {
		let registry = SchemaRegistry::load_default().expect("frozen schemas load in the dev tree");
		let tools = openai_tools(&registry);
		assert_eq!(tools.len(), 22, "frozen face");
		assert_eq!(tools[0]["type"], "function");
		let name = tools[0]["function"]["name"].as_str().unwrap();
		assert!(registry.get(name).is_some(), "unknown name {name}");
		// parameters must still be an object schema
		assert_eq!(tools[0]["function"]["parameters"]["type"], "object");
	}
}
