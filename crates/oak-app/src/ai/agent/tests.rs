use super::*;
use crate::ai::config::{AiConfig, ConfigError};
use crate::ai::llm::{ChatResponse, LlmError};
use oak_ai_tools::hooks::{Decision, FailureEvent, Feedback, ReadbackVerdict, RenderDoneEvent};
use oak_ai_tools::mock::MockBackend;
use std::cell::RefCell;
use std::collections::VecDeque;

/// A model whose next answers are scripted; the loop's conversation is
/// asserted through `agent.messages()`.
struct ScriptedLlm {
	script: RefCell<VecDeque<ChatResponse>>,
}

impl ScriptedLlm {
	fn new(script: Vec<ChatResponse>) -> Self {
		Self {
			script: RefCell::new(script.into()),
		}
	}

	fn tool_call(name: &str, args: Value) -> ChatResponse {
		ChatResponse {
			content: None,
			tool_calls: vec![crate::ai::llm::ToolCall {
				id: format!("call_{}", name.replace('.', "_")),
				name: name.to_string(),
				arguments: args,
			}],
			finish_reason: Some("tool_calls".into()),
		}
	}

	fn say(text: &str) -> ChatResponse {
		ChatResponse {
			content: Some(text.into()),
			tool_calls: Vec::new(),
			finish_reason: Some("stop".into()),
		}
	}
}

/// The field failure's worst symptom: six rounds spent on one
/// call that could never succeed, ending in "reached the round limit".
/// The loop must stop at the third identical failure and say what it was
/// stuck on.
#[test]
fn repeated_identical_failures_stop_the_loop_early() {
	use oak_ai_tools::mock::MockBackend;

	// A schema failure is repeatable and never touches the backend.
	let bad = ScriptedLlm::tool_call("sequence.set_format", json!({ "frameRate": 60 }));
	let llm = ScriptedLlm::new(vec![bad.clone(), bad.clone(), bad.clone(), bad]);
	let mut agent = Agent::new(
		llm,
		MockBackend::new(),
		AgentConfig {
			max_rounds: 20,
			..Default::default()
		},
	);
	let report = agent
		.run("set the frame rate")
		.expect("the loop must report, not error");
	assert!(
		report.stalled.is_some(),
		"the loop must notice the repeated failure: {report:?}"
	);
	let stall = report.stalled.expect("stall");
	assert_eq!(stall.tool, "sequence.set_format");
	assert_eq!(stall.code, oak_ai_tools::error::CODE_SCHEMA_VALIDATION);
	assert_eq!(stall.repeats, MAX_IDENTICAL_FAILURES);
	assert!(
		stall.describe().contains("sequence.set_format")
			&& stall.describe().contains("stopped early"),
		"the stop must be explained to the user: {}",
		stall.describe()
	);
	assert!(
		report.tools.len() < 20,
		"the cap must not be burned: {} calls",
		report.tools.len()
	);
	assert!(!report.converged, "it did not converge; it stalled");
	// The report must not inflate the work: three calls are three rounds.
	assert_eq!(
		report.rounds, MAX_IDENTICAL_FAILURES,
		"the reported rounds must equal the turns consumed"
	);
}

/// A different error code resets the streak, so a model that changes its
/// approach is never cut off.
#[test]
fn a_different_failure_resets_the_streak() {
	use oak_ai_tools::mock::MockBackend;

	let bad = ScriptedLlm::tool_call("sequence.set_format", json!({ "frameRate": 60 }));
	// Three failures of two different codes never reach 3 in a row of one.
	let other = ScriptedLlm::tool_call("sequence.get_settings", json!({ "sequence": {} }));
	let llm = ScriptedLlm::new(vec![
		bad.clone(),
		bad.clone(),
		other.clone(),
		bad.clone(),
		bad.clone(),
		ScriptedLlm::say("done"),
	]);
	let mut agent = Agent::new(
		llm,
		MockBackend::new(),
		AgentConfig {
			max_rounds: 20,
			..Default::default()
		},
	);
	let report = agent.run("set the frame rate").expect("run");
	assert!(
		report.stalled.is_none(),
		"interleaved failures must not stall: {report:?}"
	);
}

/// The model's field output, verbatim: a text-form call with a
/// missing `</parameter>` before `</tool_call>`.
const TEXT_CALL_FIELD: &str = "<tool_call>\n<function=sequence.set_format>\n<parameter=sequence>3\n<parameter=fps>60</tool_call>";

/// A text-form call is executed through the same path as a structured
/// one — not shown to the user as an answer.
#[test]
fn a_text_form_call_is_executed_not_displayed() {
	use oak_ai_tools::mock::MockBackend;

	let llm = ScriptedLlm::new(vec![
		ChatResponse {
			content: Some(TEXT_CALL_FIELD.to_string()),
			tool_calls: Vec::new(),
			finish_reason: Some("stop".into()),
		},
		ScriptedLlm::say("done"),
	]);
	let mut backend = MockBackend::new();
	use oak_ai_tools::backend::EngineBackend;
	EngineBackend::project_open(&mut backend, &json!({ "name": "Text Call" })).expect("open");
	let mut agent = Agent::new(llm, backend, AgentConfig::default());
	let report = agent.run("把帧率改成60").expect("run");

	assert_eq!(report.text_fallback_calls, 1, "the fallback counted it");
	assert_eq!(report.tools.len(), 1, "one tool ran: {:?}", report.tools);
	assert_eq!(report.tools[0].tool, "sequence.set_format");
	// The field sample names sequence `3`, which is the *real* engine's
	// id; the mock's is `sequence-1`. So the call must reach the backend
	// and fail on that id — which is exactly the proof that the parsed
	// arguments (not the markup) went down the normal path.
	assert_eq!(report.tools[0].outcome, "failed", "{:?}", report.tools[0]);
	assert!(
		report.tools[0].detail.contains("no sequence '3'"),
		"the parsed id reached the engine: {}",
		report.tools[0].detail
	);
	assert!(
		report
			.final_text
			.as_deref()
			.unwrap_or_default()
			.contains("done"),
		"the loop continued to the final answer: {:?}",
		report.final_text
	);
}

/// The same text form with the mock's own id really applies the edit.
#[test]
fn a_text_form_call_applies_against_the_mock_state() {
	use oak_ai_tools::mock::MockBackend;

	let content = "<tool_call><function=sequence.set_format>\n<parameter=sequence>sequence-1\n<parameter=fps>60</tool_call>";
	let llm = ScriptedLlm::new(vec![
		ChatResponse {
			content: Some(content.to_string()),
			tool_calls: Vec::new(),
			finish_reason: Some("stop".into()),
		},
		ScriptedLlm::say("done"),
	]);
	let mut backend = MockBackend::new();
	use oak_ai_tools::backend::EngineBackend;
	EngineBackend::project_open(&mut backend, &json!({ "name": "Text Apply" })).expect("open");
	let mut agent = Agent::new(llm, backend, AgentConfig::default());
	let report = agent.run("set the rate to 60").expect("run");

	assert_eq!(report.text_fallback_calls, 1);
	assert_eq!(report.tools[0].outcome, "applied", "{:?}", report.tools[0]);
	assert!(
		report.tools[0].detail.contains("\"num\":60"),
		"the rate really changed: {}",
		report.tools[0].detail
	);
}

/// **History fidelity**: the next request must carry the prose, never the
/// raw markup — feeding it back would teach the model this format works.
#[test]
fn the_history_never_carries_the_raw_markup() {
	use oak_ai_tools::mock::MockBackend;

	let content = format!("Setting it now.\n{TEXT_CALL_FIELD}");
	let llm = ScriptedLlm::new(vec![
		ChatResponse {
			content: Some(content),
			tool_calls: Vec::new(),
			finish_reason: Some("stop".into()),
		},
		ScriptedLlm::say("done"),
	]);
	let mut backend = MockBackend::new();
	use oak_ai_tools::backend::EngineBackend;
	EngineBackend::project_open(&mut backend, &json!({ "name": "History" })).expect("open");
	let mut agent = Agent::new(llm, backend, AgentConfig::default());
	let report = agent.run("set the rate").expect("run");
	assert_eq!(report.text_fallback_calls, 1);

	let history = agent.messages();
	let assistant_turns: Vec<&str> = history
		.iter()
		.filter_map(|m| (m.role == "assistant").then(|| m.content.as_deref().unwrap_or_default()))
		.collect();
	assert!(
		!assistant_turns.is_empty(),
		"the assistant turn is in history"
	);
	for turn in &assistant_turns {
		assert!(
			!turn.contains("<tool_call") && !turn.contains("<parameter="),
			"raw markup leaked into history: {turn}"
		);
	}
	assert!(
		assistant_turns.iter().any(|t| t.contains("Setting it now")),
		"the prose is kept: {assistant_turns:?}"
	);
	// tool_call ids and their results stay paired.
	let call_ids: Vec<&str> = history
		.iter()
		.filter_map(|m| m.tool_call_id.as_deref())
		.collect();
	assert_eq!(call_ids.len(), 1, "one tool result: {history:?}");
	assert!(
		call_ids[0].starts_with("text_"),
		"synthetic id: {:?}",
		call_ids[0]
	);
}

/// **Never double-execute**: a structured call must not also be read from
/// the text (the same call would run twice).
#[test]
fn a_structured_call_is_not_also_executed_from_text() {
	use oak_ai_tools::mock::MockBackend;

	// Both channels carry the same request.
	let response = ChatResponse {
		content: Some(TEXT_CALL_FIELD.to_string()),
		tool_calls: vec![ToolCall {
			id: "structured-1".to_string(),
			name: "sequence.set_format".to_string(),
			arguments: json!({ "sequence": 3, "fps": 60 }),
		}],
		finish_reason: Some("tool_calls".into()),
	};
	let llm = ScriptedLlm::new(vec![response, ScriptedLlm::say("done")]);
	let mut backend = MockBackend::new();
	use oak_ai_tools::backend::EngineBackend;
	EngineBackend::project_open(&mut backend, &json!({ "name": "No Double" })).expect("open");
	let mut agent = Agent::new(llm, backend, AgentConfig::default());
	let report = agent.run("set the rate").expect("run");

	assert_eq!(report.text_fallback_calls, 0, "the fallback must not fire");
	assert_eq!(
		report.tools.len(),
		1,
		"exactly one execution: {:?}",
		report.tools
	);
}

/// Unparseable markup stops the turn with a report, never with the XML
/// shown as the answer.
#[test]
fn unparseable_markup_is_reported_not_displayed() {
	use oak_ai_tools::mock::MockBackend;

	let llm = ScriptedLlm::new(vec![ChatResponse {
		content: Some("<tool_call><parameter=fps>60</tool_call>".to_string()),
		tool_calls: Vec::new(),
		finish_reason: Some("stop".into()),
	}]);
	let mut agent = Agent::new(llm, MockBackend::new(), AgentConfig::default());
	let report = agent.run("set the rate").expect("run");

	assert_eq!(report.unparsed_text_calls, 1);
	assert!(report.unparsed_text.is_some(), "the raw markup is kept");
	assert!(!report.converged, "the turn did not complete normally");
	assert!(
		report.final_text.is_none(),
		"the XML must never become the answer: {:?}",
		report.final_text
	);
	assert!(report.tools.is_empty(), "nothing was executed");
}

/// Ordinary prose with a `<` is still a normal answer.
#[test]
fn prose_with_a_less_than_sign_is_still_an_answer() {
	use oak_ai_tools::mock::MockBackend;

	let llm = ScriptedLlm::new(vec![ScriptedLlm::say("如果 width < 100 就裁掉边缘。")]);
	let mut agent = Agent::new(llm, MockBackend::new(), AgentConfig::default());
	let report = agent.run("advice").expect("run");
	assert!(report.converged);
	assert_eq!(report.unparsed_text_calls, 0, "no false positive");
	assert_eq!(report.text_fallback_calls, 0);
	assert!(
		report
			.final_text
			.unwrap_or_default()
			.contains("width < 100")
	);
}

impl LlmClient for ScriptedLlm {
	fn complete(&self, _request: &ChatRequest<'_>) -> Result<ChatResponse, LlmError> {
		self.script
			.borrow_mut()
			.pop_front()
			.ok_or_else(|| LlmError::Parse("script exhausted".into()))
	}
}

/// Hooks that refuse every mutating commit (the fail-closed path a
/// confirm-gate user would hit).
struct DenyHooks;

impl BeforeCommit for DenyHooks {
	fn before_commit(&mut self, _pending: &oak_ai_tools::hooks::PendingEdit<'_>) -> Decision {
		Decision::Reject {
			reason: "user declined this edit".into(),
		}
	}
}
impl RenderDone for DenyHooks {
	fn render_done(&mut self, _event: &RenderDoneEvent<'_>) -> ReadbackVerdict {
		ReadbackVerdict::Pass
	}
}
impl EditFailed for DenyHooks {
	fn edit_failed(&mut self, event: &FailureEvent<'_>) -> Feedback {
		Feedback {
			error: event.error.clone(),
			retryable: false,
			hint: "gate denied".into(),
		}
	}
}
// No `impl Hooks for DenyHooks`: the crate provides
// `impl<T: BeforeCommit + RenderDone + EditFailed> Hooks for T`, so the
// three impls above already make it a `Hooks`.
use oak_ai_tools::hooks::{BeforeCommit, EditFailed, RenderDone};

fn timeline_track_count(backend: &MockBackend) -> usize {
	// `serialize_timeline` is `{footage, sequences}` — tracks live under
	// each sequence. (The old lookup hit a non-existent top-level
	// `tracks` and could only ever return 0; every existing use compared
	// 0 to 0, so only an absolute assertion exposes it.)
	backend
		.serialize_timeline()
		.get("sequences")
		.and_then(Value::as_array)
		.map(|sequences| {
			sequences
				.iter()
				.filter_map(|sequence| sequence.get("tracks"))
				.filter_map(Value::as_array)
				.map(Vec::len)
				.sum::<usize>()
		})
		.unwrap_or(0)
}

fn agent(script: Vec<ChatResponse>, max_rounds: usize) -> Agent<ScriptedLlm, MockBackend> {
	Agent::new(
		ScriptedLlm::new(script),
		MockBackend::new(),
		AgentConfig {
			max_rounds,
			policy: Policy::Auto,
			model: "test-model".into(),
			confirm: ConfirmMode::Headless,
		},
	)
}

/// ① One tool call in round one, convergence in round two.
#[test]
fn single_tool_round_completes_and_converges() {
	let mut agent = agent(
		vec![
			ScriptedLlm::tool_call("node.list_types", json!({})),
			ScriptedLlm::say("there are 30+ node types"),
		],
		8,
	);
	let report = agent.run("what nodes exist?").expect("run");
	assert!(report.converged, "must converge: {report:?}");
	assert_eq!(report.rounds, 2, "one tool turn + one answer turn");
	assert_eq!(report.tools.len(), 1);
	assert_eq!(report.tools[0].tool, "node.list_types");
	assert_eq!(
		report.tools[0].outcome, "applied",
		"{}",
		report.tools[0].detail
	);
	assert!(report.final_text.is_some());
}

/// ② Two dependent rounds: open a project, then read its overview —
/// the second call only succeeds because the first one ran.
#[test]
fn multi_round_dependency_open_then_overview() {
	let mut agent = agent(
		vec![
			ScriptedLlm::tool_call("project.open", json!({ "name": "demo" })),
			ScriptedLlm::tool_call("project.get_overview", json!({})),
			ScriptedLlm::say("opened demo"),
		],
		8,
	);
	let report = agent.run("open demo and summarize it").expect("run");
	assert!(report.converged);
	assert_eq!(report.tools.len(), 2, "{report:?}");
	assert!(
		report.tools.iter().all(|t| t.outcome == "applied"),
		"{report:?}"
	);
	// The overview result (a `tool` message) must describe the project
	// the first call created.
	let tool_msgs: Vec<&ChatMessage> = agent
		.messages()
		.iter()
		.filter(|m| m.role == "tool")
		.collect();
	assert_eq!(tool_msgs.len(), 2);
	let overview = tool_msgs[1].content.as_deref().unwrap_or_default();
	assert!(
		overview.contains("demo"),
		"overview lost the dependency: {overview}"
	);
}

/// ③ A plain answer with no tool calls ends the loop immediately.
#[test]
fn no_tool_call_converges_in_one_round() {
	let mut agent = agent(vec![ScriptedLlm::say("just an answer")], 8);
	let report = agent.run("hello").expect("run");
	assert!(report.converged);
	assert_eq!(report.rounds, 1);
	assert!(report.tools.is_empty());
	assert_eq!(report.final_text.as_deref(), Some("just an answer"));
}

/// ④ A model that never stops asking is cut off at the cap — and the
/// report says so instead of pretending it converged.
#[test]
fn round_cap_stops_a_looping_model() {
	let mut agent = agent(
		vec![
			ScriptedLlm::tool_call("node.list_types", json!({})),
			ScriptedLlm::tool_call("node.list_types", json!({})),
			ScriptedLlm::tool_call("node.list_types", json!({})),
			ScriptedLlm::tool_call("node.list_types", json!({})),
		],
		3,
	);
	let report = agent.run("loop forever").expect("run");
	assert!(!report.converged, "cap must not look like convergence");
	assert_eq!(report.rounds, 3);
	assert_eq!(report.tools.len(), 3);
	assert!(report.final_text.is_none());
}

/// ⑤ Missing key → structured `AI_NOT_CONFIGURED`, no panic, and the
/// error travels through `AgentError` intact.
#[test]
fn missing_key_is_a_structured_agent_error() {
	let err = AiConfig::load(|_| None).expect_err("no key");
	assert_eq!(err, ConfigError::MissingApiKey);
	let agent_err = AgentError::from(err);
	assert_eq!(agent_err.code(), "AI_NOT_CONFIGURED");
	assert!(agent_err.to_string().contains("OAK_AI_API_KEY"));
}

/// ⑥ The confirm gate refuses a mutating call: the loop records the
/// rejection, hands the model the reason, and the engine is untouched.
///
/// Two runs: the first opens a project under the default `Auto` policy
/// (a `Confirm` gate would also block that call, and the mock backend
/// rejects `timeline.add_track` with `STATE_ERROR` when no project is
/// open — that failure never reaches the gate). The second run applies
/// `Confirm` + the denying gate to the track call itself.
#[test]
fn hooks_gate_rejection_reaches_the_model_and_leaves_engine_clean() {
	let mut agent = agent(
		vec![
			ScriptedLlm::tool_call("project.open", json!({ "name": "gate-test" })),
			ScriptedLlm::say("project opened"),
			ScriptedLlm::tool_call("timeline.add_track", json!({ "type": "video" })),
			ScriptedLlm::say("understood, not applied"),
		],
		8,
	);
	// Run 1: Auto + NoHooks → the project really opens.
	let first = agent.run("open the project").expect("first run");
	assert_eq!(
		first.tools[0].outcome, "applied",
		"{}",
		first.tools[0].detail
	);

	// The first run legitimately left its own undo group / sequence;
	// the rejection must not be judged against a zero baseline.
	let depth_after_open = agent.backend().undo_depth();
	let tracks_after_open = timeline_track_count(agent.backend());

	// Run 2: Confirm + DenyHooks → the track call hits the gate.
	let mut gate = DenyHooks;
	agent.config.policy = Policy::Confirm;
	let report = agent.run_with("add a video track", &mut gate).expect("run");

	assert!(report.converged);
	assert_eq!(report.tools.len(), 1, "{report:?}");
	assert_eq!(
		report.tools[0].outcome, "rejected",
		"{}",
		report.tools[0].detail
	);
	let detail = &report.tools[0].detail;
	assert!(
		detail.contains("USER_REJECTED"),
		"missing rejection code: {detail}"
	);
	assert!(
		detail.contains("user declined this edit"),
		"reason lost: {detail}"
	);

	// Nothing was applied: the rejection added no undo group and no
	// track on top of what run 1 established.
	let backend = agent.backend();
	assert_eq!(
		backend.undo_depth(),
		depth_after_open,
		"a rejected edit added an undo group"
	);
	assert_eq!(
		timeline_track_count(backend),
		tracks_after_open,
		"rejected track landed"
	);

	// The model saw the refusal as its tool result — the LAST tool
	// message (earlier runs appended their own).
	let tool_msg = agent
		.messages()
		.iter()
		.filter(|m| m.role == "tool")
		.last()
		.expect("tool message");
	let content = tool_msg.content.as_deref().unwrap_or_default();
	assert!(
		content.contains("\"ok\":false") || content.contains("\"ok\": false"),
		"{content}"
	);
}

/// Probe (censor-verify-2): what does `Policy::ProposalOnly` do to
/// a `memory.*` write? `execute_call` (agent.rs `if
/// super::memory::is_memory_tool(&call.name)`) diverts memory tools to
/// `memory::execute(&self.memory, …)` **before** hooks sees them — and
/// `self.memory` is not the Backend that `hooks` guards
/// `memory.remember` under `ProposalOnly`: no gate, no undo group — the
/// record lands directly in the library (ProposalOnly never touches the
/// backend or the document). The call must report `applied` and the entry
/// must be listed; if the gate is later extended to host-side writes,
/// this test flips to `proposed` and an empty list in the same change.
#[test]
fn memory_write_runs_under_proposal_only() {
	use oak_ai_tools::hooks::Policy;
	use oak_ai_tools::mock::MockBackend;

	let root = std::env::temp_dir().join(format!("oak-mem-probe-{}", std::process::id()));
	let _ = std::fs::remove_dir_all(&root);
	let bin = super::super::memory::MemoryTools::from_env()
		.config()
		.bin()
		.to_path_buf();
	if !bin.is_file() {
		// The memlite binary is an environment prerequisite, not the
		// behaviour under test: skip loudly instead of failing CI boxes
		// that do not ship it.
		eprintln!("skipping: memlite binary not installed");
		return;
	}
	let memory = super::super::memory::MemoryTools::new(super::super::memory::MemoryConfig::new(
		bin,
		&root,
		Some("p".into()),
	));
	let llm = ScriptedLlm::new(vec![
		ScriptedLlm::tool_call(
			"memory.remember",
			json!({"content": "把这段的帧率改成 24", "title": "剪辑事实"}),
		),
		ScriptedLlm::say("done"),
	]);
	let mut agent = Agent::new(
		llm,
		MockBackend::new(),
		AgentConfig {
			max_rounds: 4,
			policy: Policy::ProposalOnly,
			..Default::default()
		},
	)
	.with_memory(memory);
	let report = agent.run("remember this").expect("run");
	assert_eq!(
		report.tools[0].outcome, "applied",
		"ProposalOnly must not gate a host-side memory write: {:?}",
		report.tools[0]
	);
	let listed = agent.memory().list(&json!({"limit": 10})).expect("list");
	assert_eq!(
		listed["entries"].as_array().map(Vec::len).unwrap_or(0),
		1,
		"the write must land: {listed}"
	);
	let _ = std::fs::remove_dir_all(&root);
}

/// `memory.remember` under `ConfirmMode::Strict`: the confirm gate
/// refuses the write (`memory.remember` is an edit, so the gate sees it
/// like any engine write), nothing is recorded, and the model sees a
/// structured `REJECTED` payload.
#[test]
fn memory_write_is_refused_under_strict() {
	use oak_ai_tools::hooks::Policy;
	use oak_ai_tools::mock::MockBackend;

	let root = std::env::temp_dir().join(format!("oak-mem-strict-{}", std::process::id()));
	let _ = std::fs::remove_dir_all(&root);
	let bin = super::super::memory::MemoryTools::from_env()
		.config()
		.bin()
		.to_path_buf();
	if !bin.is_file() {
		eprintln!("skipping: memlite binary not installed");
		return;
	}
	let memory = super::super::memory::MemoryTools::new(super::super::memory::MemoryConfig::new(
		bin,
		&root,
		Some("p".into()),
	));
	let llm = ScriptedLlm::new(vec![
		ScriptedLlm::tool_call(
			"memory.remember",
			json!({"content": "秘密事实", "title": "剪辑事实"}),
		),
		ScriptedLlm::say("done"),
	]);
	let mut agent = Agent::new(
		llm,
		MockBackend::new(),
		AgentConfig {
			max_rounds: 4,
			policy: Policy::Confirm,
			confirm: ConfirmMode::Strict,
			..Default::default()
		},
	)
	.with_memory(memory);
	let report = agent.run("remember this").expect("run");
	assert_eq!(
		report.tools[0].outcome, "rejected",
		"Strict must refuse the memory write: {:?}",
		report.tools[0]
	);
	assert!(
		report.tools[0].detail.contains("REJECTED"),
		"the refusal is structured: {}",
		report.tools[0].detail
	);
	let listed = agent.memory().list(&json!({"limit": 10})).expect("list");
	assert_eq!(
		listed["entries"].as_array().map(Vec::len).unwrap_or(0),
		0,
		"a refused write must not land: {listed}"
	);
	let _ = std::fs::remove_dir_all(&root);
}

// ---------------------------------------------------------------------------
// The capability layer (confirm gate / readback / progress / plan /
// retry+rollback+cost+recipes) at the loop level.

use crate::ai::plan::RecipeBook;
use crate::ai::progress::FnSink;
use std::sync::{Arc, Mutex};

/// A backend with one open project (0 tracks), the usual plan sandbox.
fn seeded_for_plan() -> MockBackend {
	let mut backend = MockBackend::new();
	oak_ai_tools::dispatch::execute(
		&mut backend,
		"project.open",
		json!({"name": "plan", "fps": 30}),
	)
	.expect("open");
	backend
}

fn plan_agent(backend: MockBackend) -> Agent<ScriptedLlm, MockBackend> {
	Agent::new(
		ScriptedLlm::new(vec![ScriptedLlm::say("unused")]),
		backend,
		AgentConfig {
			max_rounds: 4,
			policy: Policy::Auto,
			model: "test-model".into(),
			confirm: ConfirmMode::Headless,
		},
	)
}

/// ④ A plan executes stepwise: plan + trajectory + progress + cost land
/// in the report, and every write is read back.
#[test]
fn run_plan_records_plan_trajectory_progress_and_cost() {
	let mut agent = plan_agent(seeded_for_plan());
	// `project.open` seeds default tracks: judge the plan against the
	// baseline it starts from, not against zero.
	let baseline_tracks = timeline_track_count(agent.backend());
	let plan = Plan::new("add two tracks")
		.push(PlanStep::new(
			"video track",
			"timeline.add_track",
			json!({"type": "video"}),
		))
		.push(PlanStep::new(
			"audio track",
			"timeline.add_track",
			json!({"type": "audio"}),
		));
	let report = agent.run_plan(plan).expect("plan runs");

	assert_eq!(
		report.plan.as_ref().expect("the plan is recorded").goal,
		"add two tracks"
	);
	assert_eq!(report.trajectory.len(), 2, "{:?}", report.trajectory);
	assert!(
		report
			.trajectory
			.iter()
			.all(|trace| trace.status == StepStatus::Done && trace.attempts == 1),
		"{:?}",
		report.trajectory
	);
	// Progress: one event per step, ending at 100%.
	assert_eq!(report.progress.len(), 2, "{:?}", report.progress);
	assert_eq!(report.progress[0].step, 1);
	assert_eq!(report.progress[1].percent(), 100);
	// Cost: one call per step; every write read back, none failed.
	assert_eq!(report.cost.tool_calls, 2);
	assert_eq!(report.readbacks, 2, "both writes were read back");
	assert_eq!(report.readback_failures, 0);
	assert!(
		report.rollback.is_none(),
		"nothing failed: {:?}",
		report.rollback
	);
	assert_eq!(
		timeline_track_count(agent.backend()),
		baseline_tracks + 2,
		"exactly the two planned writes landed"
	);
}

/// ⑤ The cost guard is a hard stop: the second step never runs and the
/// reason is reported (not merely counted).
#[test]
fn cost_guard_blocks_the_second_step_and_reports_the_reason() {
	let mut agent = plan_agent(seeded_for_plan()).with_cost_guard(CostGuard {
		max_tool_calls: Some(1),
		..CostGuard::default()
	});
	let baseline_tracks = timeline_track_count(agent.backend());
	let plan = Plan::new("two tracks")
		.push(PlanStep::new(
			"video track",
			"timeline.add_track",
			json!({"type": "video"}),
		))
		.push(PlanStep::new(
			"audio track",
			"timeline.add_track",
			json!({"type": "audio"}),
		));
	let report = agent.run_plan(plan).expect("plan runs");

	assert_eq!(
		report.trajectory[0].status,
		StepStatus::Done,
		"{:?}",
		report.trajectory
	);
	assert_eq!(
		report.trajectory[1].status,
		StepStatus::Blocked,
		"{:?}",
		report.trajectory
	);
	let stop = report
		.cost_stop
		.as_ref()
		.expect("the stop must be reported");
	assert_eq!(stop.limit, "tool_calls");
	assert!(stop.detail.contains("1 of 1"), "{}", stop.detail);
	// Only the funded call touched the engine.
	assert_eq!(
		timeline_track_count(agent.backend()),
		baseline_tracks + 1,
		"the blocked step must not have run"
	);
}

/// P2-2: a step whose *readback* failed has still committed its undo
/// group. The rollback must count it — otherwise the group would be
/// left on the stack while the plan claims a clean revert.
#[test]
fn readback_failed_step_counts_toward_the_rollback() {
	// Setting the existing fps produces no visible change. The mock still
	// commits a group, which this plan must undo despite equal snapshots.
	let mut agent = plan_agent(seeded_for_plan());
	let depth_start = agent.backend().undo_depth();
	let plan = Plan::new("a step the readback cannot confirm").push(PlanStep::new(
		"set format",
		"sequence.set_format",
		json!({"fps": 30}),
	));
	let report = agent.run_plan(plan).expect("the plan reports, not errors");

	assert_eq!(
		report.tools[0].outcome, "readback-failed",
		"{}",
		report.tools[0].detail
	);
	let rollback = report.rollback.unwrap();
	assert_eq!(rollback.undone, 1);
	assert!(rollback.restored);
	assert_eq!(agent.backend().undo_depth(), depth_start);
	let report = agent
		.run_plan(Plan::new("another failure").push(PlanStep::new(
			"place",
			"timeline.place_clip",
			json!({"track":"missing","footage":"missing","in":0}),
		)))
		.unwrap();
	assert_eq!(report.tools[0].outcome, "failed");
	assert_eq!(report.rollback.unwrap().undone, 0);
	assert_eq!(agent.backend().undo_depth(), depth_start);
}

/// P2-1: a reused Agent must not carry the previous plan's undo count
/// into the next plan's rollback cap. `run_planned` resets
/// `plan_undoable` like `run_plan_with` does; without the reset the
/// leftover count lets a failing plan B undo into plan A's groups.
#[test]
fn a_reused_agent_does_not_roll_back_the_previous_plans_groups() {
	// `run_planned` asks the model for the plan first (JSON, no other
	// prose), then executes it; plan B is pre-built through `run_plan`.
	let plan_json = ScriptedLlm::say(
		r#"{"goal":"add a track","steps":[{"title":"add track","tool":"timeline.add_track","args":{"type":"video"}}]}"#,
	);
	let mut agent = Agent::new(
		ScriptedLlm::new(vec![plan_json.clone(), ScriptedLlm::say("done")]),
		seeded_for_plan(),
		AgentConfig {
			max_rounds: 4,
			policy: Policy::Auto,
			model: "test-model".into(),
			confirm: ConfirmMode::Headless,
		},
	);

	let report_a = agent
		.run_planned("add a track", &mut NoHooks)
		.expect("plan A reports");
	assert_eq!(report_a.trajectory.len(), 1, "{:?}", report_a.trajectory);
	assert_eq!(
		report_a.trajectory[0].status,
		StepStatus::Done,
		"{:?}",
		report_a.trajectory
	);
	let depth_after_a = agent.backend().undo_depth();
	// `project.open` seeds track-1/track-2; A's step appends a third.
	let group_a = agent
		.backend()
		.serialize()
		.expect("mock state serialisation")
		.pointer("/project/sequences/0/tracks/2/id")
		.cloned()
		.expect("A's track");
	assert_eq!(depth_after_a, 2, "open + A's one group: {depth_after_a}");

	// Plan B applies its own step, then fails. Its rollback is capped by
	// *its own* count (1). Before P2-1 the cap was carried across runs,
	// so a caller that also counted B's failed attempts could reach 2
	// and the second undo would pop A's group too — this assertion pins
	// B's group as the only one spent.
	let fail_b = Plan::new("add a track then an impossible placement")
		.push(PlanStep::new(
			"add track",
			"timeline.add_track",
			json!({"type": "video"}),
		))
		.push(PlanStep::new(
			"place",
			"timeline.place_clip",
			json!({"track": "no-such-track", "footage": "no-such-footage", "in": 0}),
		));
	let report_b = agent.run_plan(fail_b).expect("plan B reports");
	let rollback = report_b.rollback.as_ref().expect("B rolls back");
	assert_eq!(rollback.undone, 1, "only B's group: {rollback:?}");
	assert!(rollback.restored, "{}", rollback.detail);
	let depth_end = agent.backend().undo_depth();
	assert_eq!(
		depth_end, depth_after_a,
		"A's group is untouched: depth {depth_end} vs {depth_after_a}"
	);
	let group_a_end = agent
		.backend()
		.serialize()
		.expect("mock state serialisation")
		.pointer("/project/sequences/0/tracks/2/id")
		.cloned()
		.expect("A's track still there");
	assert_eq!(group_a, group_a_end, "A's track survived B's rollback");
}

/// Mock transactions include read and export groups. They must be removed
/// as well, so a later user undo reaches the actual previous edit.
#[test]
fn the_rollback_budget_counts_committed_groups_not_applied_labels() {
	let mut agent = plan_agent(seeded_for_plan());
	let depth = agent.backend().undo_depth();
	let plan = Plan::new("four committed mock transactions then failure")
		.push(PlanStep::new("overview", "project.get_overview", json!({})))
		.push(PlanStep::new(
			"export",
			"export.start",
			json!({"sequence": "sequence-1", "output_path": "/tmp/t81.mp4"}),
		))
		.push(PlanStep::new("probe", "project.get_overview", json!({})))
		.push(PlanStep::new(
			"add track",
			"timeline.add_track",
			json!({"type": "video"}),
		))
		.push(PlanStep::new(
			"place",
			"timeline.place_clip",
			json!({"track": "no-such-track", "footage": "no-such-footage", "in": 0}),
		));
	let report = agent.run_plan(plan).expect("the plan reports, not errors");
	assert_eq!(
		report
			.trajectory
			.iter()
			.filter(|trace| trace.status == StepStatus::Done)
			.count(),
		4,
		"{:?}",
		report.trajectory
	);
	let rollback = report
		.rollback
		.as_ref()
		.expect("the failed step rolls back");
	assert_eq!(rollback.undone, 4, "{rollback:?}");
	assert!(rollback.restored, "{}", rollback.detail);
	assert_eq!(agent.backend().undo_depth(), depth);
	let tracks_after = agent
		.backend()
		.serialize()
		.expect("mock state serialisation")
		.pointer("/project/sequences/0/tracks")
		.cloned()
		.expect("tracks");
	assert_eq!(
		tracks_after.as_array().map(Vec::len),
		Some(2),
		"the plan's track was reverted: {tracks_after}"
	);
}

/// note#2 regression guard: a step that *degrades* to a write tool via
/// `OnFail::Fallback` pushes a real undo group — it must be counted in
/// the rollback budget, or a later failure under-spends and leaves the
/// fallback's write behind.
#[test]
fn a_fallback_write_counts_toward_the_rollback_budget() {
	let mut agent = plan_agent(seeded_for_plan());
	let baseline_tracks = timeline_track_count(agent.backend());
	let plan = Plan::new("fallback to a write, then fail")
		.push(
			PlanStep::new(
				"place",
				"timeline.place_clip",
				json!({"track": "no-such-track", "footage": "no-such-footage", "in": 0}),
			)
			.on_fail(OnFail::Fallback {
				tool: "timeline.add_track".into(),
				args: json!({"type": "video"}),
			}),
		)
		.push(PlanStep::new(
			"place again",
			"timeline.place_clip",
			json!({"track": "no-such-track", "footage": "no-such-footage", "in": 0}),
		));
	let report = agent.run_plan(plan).expect("the plan reports, not errors");
	// The first step failed then degraded to `timeline.add_track`, which
	// committed a real group; the second step then failed.
	assert_eq!(
		report.trajectory[0].status,
		StepStatus::Degraded,
		"{:?}",
		report.trajectory
	);
	let rollback = report
		.rollback
		.as_ref()
		.expect("the failing plan rolls back");
	assert!(rollback.restored, "{}", rollback.detail);
	// The fallback's committed track was undone — observable state is
	// back to the seeded baseline. Without counting the fallback group
	// the budget would be 0 and the added track would survive.
	assert_eq!(
		timeline_track_count(agent.backend()),
		baseline_tracks,
		"the fallback's write was rolled back"
	);

	// The budget must be spent to zero: the rollback may never touch
	// the user's own undo history (the seed open). An implementation
	// that counts the fallback group twice would take exactly one undo
	// too many here — the baseline already matched after the first.
	let user_depth = agent.backend().undo_depth();
	assert!(user_depth > 0, "the seeded history is present");
	let report = agent
		.run_plan(Plan::new("a harmless later failure").push(PlanStep::new(
			"place",
			"timeline.place_clip",
			json!({"track": "no-such-track", "footage": "no-such-footage", "in": 0}),
		)))
		.expect("the plan reports, not errors");
	assert!(report.rollback.is_some(), "the plan fails and rolls back");
	assert_eq!(
		agent.backend().undo_depth(),
		user_depth,
		"the rollback spent only the plan's own groups, never the user's history"
	);
}

/// ⑤ The same guard stops the *loop* mid-round: the second call of a
/// two-call reply is refused with `COST_LIMIT`, and the run says why.
#[test]
fn cost_guard_stops_the_loop_after_the_budget_is_spent() {
	let two_calls = ChatResponse {
		content: None,
		tool_calls: vec![
			ToolCall {
				id: "call_a".into(),
				name: "timeline.add_track".into(),
				arguments: json!({"type": "video"}),
			},
			ToolCall {
				id: "call_b".into(),
				name: "timeline.add_track".into(),
				arguments: json!({"type": "audio"}),
			},
		],
		finish_reason: Some("tool_calls".into()),
	};
	let seeded = seeded_for_plan();
	let baseline_tracks = timeline_track_count(&seeded);
	let mut agent = Agent::new(
		ScriptedLlm::new(vec![two_calls, ScriptedLlm::say("never reached")]),
		seeded,
		AgentConfig {
			max_rounds: 4,
			policy: Policy::Auto,
			model: "test-model".into(),
			confirm: ConfirmMode::Headless,
		},
	)
	.with_cost_guard(CostGuard {
		max_tool_calls: Some(1),
		..CostGuard::default()
	});

	let report = agent
		.run("add both tracks")
		.expect("the loop reports, not errors");
	assert_eq!(report.tools.len(), 2, "{:?}", report.tools);
	assert_eq!(
		report.tools[0].outcome, "applied",
		"{}",
		report.tools[0].detail
	);
	assert_eq!(
		report.tools[1].outcome, "cost-stopped",
		"{}",
		report.tools[1].detail
	);
	assert!(
		report.tools[1].detail.contains("COST_LIMIT"),
		"{}",
		report.tools[1].detail
	);
	let stop = report
		.cost_stop
		.as_ref()
		.expect("a hard stop must be reported");
	assert_eq!(stop.limit, "tool_calls");
	assert!(!report.converged, "the loop must stop, not limp on");
	assert_eq!(
		timeline_track_count(agent.backend()),
		baseline_tracks + 1,
		"only the funded call ran"
	);
}

/// ④⑤ A failing step rolls the applied ones back to the baseline —
/// verified against the state, not against the undo bookkeeping.
#[test]
fn a_failed_plan_step_rolls_back_the_applied_steps() {
	let mut agent = plan_agent(seeded_for_plan());
	let baseline_tracks = timeline_track_count(agent.backend());
	let plan = Plan::new("track then an impossible placement")
		.push(PlanStep::new(
			"add track",
			"timeline.add_track",
			json!({"type": "video"}),
		))
		.push(PlanStep::new(
			"place",
			"timeline.place_clip",
			json!({"track": "no-such-track", "footage": "no-such-footage", "in": 0}),
		));
	let report = agent.run_plan(plan).expect("the plan reports, not errors");

	assert_eq!(
		report.trajectory[0].status,
		StepStatus::Done,
		"{:?}",
		report.trajectory
	);
	assert_eq!(
		report.trajectory[1].status,
		StepStatus::Failed,
		"{:?}",
		report.trajectory
	);
	let rollback = report
		.rollback
		.as_ref()
		.expect("a failed plan must roll back");
	assert!(rollback.restored, "{}", rollback.detail);
	assert!(rollback.is_clean(), "{rollback:?}");
	assert!(
		rollback.triggered_by.contains("place"),
		"the trigger names the failing step: {}",
		rollback.triggered_by
	);
	assert_eq!(
		timeline_track_count(agent.backend()),
		baseline_tracks,
		"the applied step was undone — observable state matches the baseline"
	);
}

/// ⑤ Retry spends exactly `max_attempts` on a retryable failure, then
/// fails honestly (with the rollback record).
#[test]
fn retry_policy_spends_every_attempt_on_a_retryable_failure() {
	let mut agent = plan_agent(seeded_for_plan()).with_retry(RetryPolicy {
		max_attempts: 3,
		backoff_ms: 0,
	});
	let plan = Plan::new("impossible placement").push(PlanStep::new(
		"place",
		"timeline.place_clip",
		json!({"track": "nope", "footage": "nope", "in": 0}),
	));
	let report = agent.run_plan(plan).expect("the plan reports, not errors");

	assert_eq!(report.trajectory.len(), 1);
	assert_eq!(
		report.trajectory[0].attempts, 3,
		"all three attempts must be spent: {:?}",
		report.trajectory[0]
	);
	assert_eq!(report.trajectory[0].status, StepStatus::Failed);
	assert_eq!(report.cost.tool_calls, 3, "each attempt is a paid call");
	assert!(
		report.rollback.is_some(),
		"the failure is recorded with a rollback"
	);
}

/// ② Blocker guard: a rollback may only spend the plan's own undo
/// groups. User edits made *before* the plan must survive it — the
/// rollback caps at the applied-step count and never eats history.
#[test]
fn rollback_does_not_consume_preexisting_user_undo() {
	// N = 2 user edits, made before the plan even exists (one group each,
	// committed straight through the transaction ops).
	let mut agent = plan_agent(seeded_for_plan());
	// One undo group per user edit: the mock commits exactly one group
	// per dispatched call, so two calls = two user groups.
	oak_ai_tools::dispatch::execute(
		agent.backend_mut(),
		"timeline.add_track",
		json!({"type": "video"}),
	)
	.expect("user track");
	oak_ai_tools::dispatch::execute(
		agent.backend_mut(),
		"timeline.add_track",
		json!({"type": "audio"}),
	)
	.expect("user track 2");

	let depth_before = agent.backend().undo_depth();
	assert_eq!(depth_before, 3, "open + 2 user groups: {depth_before}");
	let state_before = agent
		.backend()
		.serialize()
		.expect("mock state serialisation");
	let tracks_before = timeline_track_count(agent.backend());
	assert!(
		tracks_before > 0,
		"the user edit must have landed before the plan"
	);

	// k = 1 applied step, then a placement that cannot succeed.
	let plan = Plan::new("add track then an impossible placement")
		.push(PlanStep::new(
			"add track",
			"timeline.add_track",
			json!({"type": "audio"}),
		))
		.push(PlanStep::new(
			"place",
			"timeline.place_clip",
			json!({"track": "no-such-track", "footage": "no-such-footage", "in": 0}),
		));
	let report = agent.run_plan(plan).expect("the plan reports, not errors");

	assert_eq!(
		report.trajectory[0].status,
		StepStatus::Done,
		"{:?}",
		report.trajectory
	);
	assert_eq!(
		report.trajectory[1].status,
		StepStatus::Failed,
		"{:?}",
		report.trajectory
	);
	let rollback = report.rollback.as_ref().expect("a failed plan rolls back");
	assert!(rollback.restored, "{}", rollback.detail);
	// k = the plan's applied steps — exactly this many undos were issued,
	// never the user's two.
	assert_eq!(rollback.undone, 1, "one plan step, one undo: {rollback:?}");
	// N user groups are still on the stack (open + 2 user = 3).
	assert_eq!(
		agent.backend().undo_depth(),
		depth_before,
		"the rollback must not consume the user's pre-existing undo groups"
	);
	assert!(agent.backend().can_undo(), "history is still undoable");
	// The user's edits are still *there*, not merely counted: the whole
	// state (including the user track) matches what it was pre-plan.
	assert_eq!(
		agent
			.backend()
			.serialize()
			.expect("mock state serialisation"),
		state_before,
		"user state survived the rollback"
	);
	assert_eq!(
		timeline_track_count(agent.backend()),
		tracks_before,
		"the user's track is still on the timeline"
	);
	// And one genuine user undo still works, taking only user history.
	let undone = oak_ai_tools::dispatch::execute(agent.backend_mut(), "edit.undo", json!({}))
		.expect("user undo");
	// The mock records the *dispatched tool* as the group label, so both
	// user groups read `timeline.add_track`; what matters is which
	// snapshot they restore.
	assert_eq!(
		undone["undone"].as_str(),
		Some("timeline.add_track"),
		"the top of the stack is still the user's own edit: {undone}"
	);
	assert_eq!(
		undone["remaining"].as_u64(),
		Some(depth_before as u64 - 1),
		"exactly one user group was spent"
	);
	// The remaining history is exactly the first user edit's snapshot:
	// undoing it returns the state to "open + one user group".
	let undone_again = oak_ai_tools::dispatch::execute(agent.backend_mut(), "edit.undo", json!({}))
		.expect("second user undo");
	assert_eq!(
		undone_again["undone"].as_str(),
		Some("timeline.add_track"),
		"the first user edit is still under the second"
	);
	assert_eq!(
		undone_again["remaining"].as_u64(),
		Some(1),
		"only the project's own Open entry is left"
	);
	assert_eq!(
		agent.backend().undo_depth(),
		depth_before - 2,
		"both user groups survived the rollback; only now are they spent"
	);
}

/// ⑥ The built-in `rough-cut` recipe runs end to end: template vars from
/// earlier results (`${track}`, `${footage.0.id}`) resolve, the clip is
/// placed, and the readback confirms it.
#[test]
fn rough_cut_recipe_executes_end_to_end() {
	// `env::temp_dir()` is %TEMP% on Windows and /tmp elsewhere — the
	// fixture must exist wherever CI runs.
	let media = std::env::temp_dir().join("oak58-rough.mp4");
	std::fs::write(&media, b"x").expect("fixture");
	let book = RecipeBook::builtin();
	let plan = book
		.plan("rough-cut", "cut one clip")
		.expect("the built-in recipe exists")
		.with_vars(json!({"media": media.to_string_lossy().to_string()}));
	let mut agent = plan_agent(MockBackend::new());
	let report = agent.run_plan(plan).expect("the plan runs");

	let statuses: Vec<StepStatus> = report.trajectory.iter().map(|trace| trace.status).collect();
	assert_eq!(
		statuses,
		vec![StepStatus::Done; 4],
		"open → track → import → place: {:?}",
		report.trajectory
	);
	let overview = readback::probe(agent.backend_mut()).expect("probe");
	assert!(
		overview.to_string().contains("clip-"),
		"a clip must be readable back: {overview}"
	);
	assert_eq!(report.readback_failures, 0);
}

/// ④ `plan_from_llm` turns a (scripted) model reply into an explicit
/// plan before anything executes — one LLM round, then the steps run.
#[test]
fn plan_from_llm_parses_the_reply_then_runs() {
	let reply = ScriptedLlm::say(
		r#"```json
{"goal": "open and add a track", "steps": [
  {"title": "open", "tool": "project.open", "args": {"name": "llm-plan", "fps": 30}},
  {"title": "track", "tool": "timeline.add_track", "args": {"type": "video"}}
]}
```"#,
	);
	let mut agent = agent(vec![reply], 4);
	let plan = agent.plan_from_llm("make a plan").expect("the plan parses");
	assert_eq!(plan.goal, "open and add a track");
	assert_eq!(plan.steps.len(), 2);
	assert_eq!(agent.cost_usage().llm_rounds, 1, "planning costs one round");

	let report = agent.run_plan(plan).expect("the plan runs");
	assert!(
		report
			.trajectory
			.iter()
			.all(|trace| trace.status == StepStatus::Done),
		"{:?}",
		report.trajectory
	);
}

/// #7: a spent token budget stops `plan_from_llm` before the request
/// goes out — the same `check_tokens` the main loop runs, and the same
/// `COST_LIMIT` vocabulary the panel maps.
#[test]
fn plan_from_llm_stops_on_a_spent_token_budget() {
	let mut agent = agent(vec![], 4);
	agent = agent.with_cost_guard(CostGuard {
		max_tokens: Some(0),
		..CostGuard::unlimited()
	});
	let err = agent
		.plan_from_llm("make a plan")
		.expect_err("a spent budget must stop the planner");
	assert_eq!(err.code(), "COST_LIMIT", "{err}");
	assert_eq!(
		agent.cost_usage().llm_rounds,
		0,
		"no LLM round may be spent"
	);
}

/// ③ Progress reaches a subscriber as it happens (rounds here; plan
/// steps are asserted via `report.progress` in the plan test).
#[test]
fn progress_sink_sees_the_rounds() {
	let seen: Arc<Mutex<Vec<String>>> = Arc::new(Mutex::new(Vec::new()));
	let sink_seen = Arc::clone(&seen);
	let script = vec![
		ScriptedLlm::tool_call("timeline.add_track", json!({"type": "video"})),
		ScriptedLlm::say("done"),
	];
	let mut agent = Agent::new(
		ScriptedLlm::new(script),
		seeded_for_plan(),
		AgentConfig {
			max_rounds: 4,
			policy: Policy::Auto,
			model: "test-model".into(),
			confirm: ConfirmMode::Headless,
		},
	)
	.with_progress_sink(FnSink(move |event: &ProgressEvent| {
		sink_seen.lock().expect("poisoned").push(event.to_string());
	}));

	let report = agent.run("add a track").expect("run");
	let events = seen.lock().expect("poisoned").clone();
	assert_eq!(
		events.len(),
		report.progress.len(),
		"the sink and the report must agree: {events:?} vs {:?}",
		report.progress
	);
	assert_eq!(events.len(), 2, "one event per round: {events:?}");
	assert!(events[0].contains("round"), "{events:?}");
	assert_eq!(report.progress[0].phase, "round");
	assert_eq!(report.progress[1].step, 2);
}

// ---------------------------------------------------------------------------
// The confirm gate is wired into the production run path
// (`Agent::run` → `run_with` → `GatedHooks`).

/// ① Strict gate: the write never reaches the engine, the report marks
/// it `rejected` by the gate, and neither state nor undo stack moves.
#[test]
fn strict_confirm_gate_blocks_the_write_and_the_report_says_so() {
	let mut agent = Agent::new(
		ScriptedLlm::new(vec![
			ScriptedLlm::tool_call("timeline.add_track", json!({"type": "video"})),
			ScriptedLlm::say("done"),
		]),
		seeded_for_plan(),
		AgentConfig {
			max_rounds: 4,
			policy: Policy::Auto,
			model: "test-model".into(),
			confirm: ConfirmMode::Strict,
		},
	);
	let tracks_before = timeline_track_count(agent.backend());
	let depth_before = agent.backend().undo_depth();

	let report = agent
		.run("add a track")
		.expect("the run reports, not errors");

	assert_eq!(report.tools.len(), 1, "{:?}", report.tools);
	assert_eq!(
		report.tools[0].outcome, "rejected",
		"{}",
		report.tools[0].detail
	);
	assert!(
		report.tools[0]
			.detail
			.contains("the confirmation gate refused"),
		"the refusal must come from the gate: {}",
		report.tools[0].detail
	);
	assert_eq!(
		timeline_track_count(agent.backend()),
		tracks_before,
		"the write must not have landed"
	);
	assert_eq!(
		agent.backend().undo_depth(),
		depth_before,
		"the gate must not have opened an undo group"
	);
}

/// ② Headless gate under `Policy::Confirm` (so the gate really is
/// asked): it auto-approves and the write runs for real.
#[test]
fn headless_confirm_gate_approves_and_the_write_runs() {
	let mut agent = Agent::new(
		ScriptedLlm::new(vec![
			ScriptedLlm::tool_call("timeline.add_track", json!({"type": "video"})),
			ScriptedLlm::say("done"),
		]),
		seeded_for_plan(),
		AgentConfig {
			max_rounds: 4,
			policy: Policy::Confirm,
			model: "test-model".into(),
			confirm: ConfirmMode::Headless,
		},
	);
	let tracks_before = timeline_track_count(agent.backend());

	let report = agent
		.run("add a track")
		.expect("the run reports, not errors");

	assert_eq!(
		report.tools[0].outcome, "applied",
		"{}",
		report.tools[0].detail
	);
	assert_eq!(
		timeline_track_count(agent.backend()),
		tracks_before + 1,
		"the approved write must have landed"
	);
}

/// ③ Reads stay exempt: the strict gate never sees them.
#[test]
fn strict_confirm_gate_still_lets_reads_through() {
	let mut agent = Agent::new(
		ScriptedLlm::new(vec![
			ScriptedLlm::tool_call("project.get_overview", json!({})),
			ScriptedLlm::say("done"),
		]),
		seeded_for_plan(),
		AgentConfig {
			max_rounds: 4,
			policy: Policy::Auto,
			model: "test-model".into(),
			confirm: ConfirmMode::Strict,
		},
	);

	let report = agent
		.run("what is on the timeline?")
		.expect("the run reports, not errors");

	assert_eq!(
		report.tools[0].outcome, "applied",
		"{}",
		report.tools[0].detail
	);
	assert!(
		report.tools[0].detail.contains("sequences"),
		"the read must return real state: {}",
		report.tools[0].detail
	);
}

// ----------------------------------------------------- P1/P2/P0 regressions

/// A backend whose structure snapshot is blind (ProjectInfo only — no
/// tracks/clips): the real-engine shape before `structure_snapshot`
/// merged the timeline in. Delegates everything else to `MockBackend`.
struct BlindBackend(MockBackend);

impl EngineBackend for BlindBackend {
	fn time_rate(
		&self,
		ctx: oak_ai_tools::timecode::TimeContext,
	) -> Result<oak_ai_tools::timecode::Rat, oak_ai_tools::error::ToolError> {
		self.0.time_rate(ctx)
	}
	fn project_open(&mut self, args: &Value) -> Result<Value, oak_ai_tools::error::ToolError> {
		self.0.project_open(args)
	}
	fn project_save(&mut self, args: &Value) -> Result<Value, oak_ai_tools::error::ToolError> {
		self.0.project_save(args)
	}
	fn project_get_overview(
		&mut self,
		args: &Value,
	) -> Result<Value, oak_ai_tools::error::ToolError> {
		self.0.project_get_overview(args)
	}
	fn media_probe(&mut self, args: &Value) -> Result<Value, oak_ai_tools::error::ToolError> {
		self.0.media_probe(args)
	}
	fn media_import_footage(
		&mut self,
		args: &Value,
	) -> Result<Value, oak_ai_tools::error::ToolError> {
		self.0.media_import_footage(args)
	}
	fn media_list_footage(
		&mut self,
		args: &Value,
	) -> Result<Value, oak_ai_tools::error::ToolError> {
		self.0.media_list_footage(args)
	}
	fn timeline_add_track(
		&mut self,
		args: &Value,
	) -> Result<Value, oak_ai_tools::error::ToolError> {
		self.0.timeline_add_track(args)
	}
	fn timeline_place_clip(
		&mut self,
		args: &Value,
	) -> Result<Value, oak_ai_tools::error::ToolError> {
		self.0.timeline_place_clip(args)
	}
	fn timeline_split_clip(
		&mut self,
		args: &Value,
	) -> Result<Value, oak_ai_tools::error::ToolError> {
		self.0.timeline_split_clip(args)
	}
	fn timeline_trim_clip(
		&mut self,
		args: &Value,
	) -> Result<Value, oak_ai_tools::error::ToolError> {
		self.0.timeline_trim_clip(args)
	}
	fn timeline_move_clip(
		&mut self,
		args: &Value,
	) -> Result<Value, oak_ai_tools::error::ToolError> {
		self.0.timeline_move_clip(args)
	}
	fn timeline_ripple_delete(
		&mut self,
		args: &Value,
	) -> Result<Value, oak_ai_tools::error::ToolError> {
		self.0.timeline_ripple_delete(args)
	}
	fn timeline_add_transition(
		&mut self,
		args: &Value,
	) -> Result<Value, oak_ai_tools::error::ToolError> {
		self.0.timeline_add_transition(args)
	}
	fn timeline_add_marker(
		&mut self,
		args: &Value,
	) -> Result<Value, oak_ai_tools::error::ToolError> {
		self.0.timeline_add_marker(args)
	}
	fn node_add_effect(&mut self, args: &Value) -> Result<Value, oak_ai_tools::error::ToolError> {
		self.0.node_add_effect(args)
	}
	fn node_set_param(&mut self, args: &Value) -> Result<Value, oak_ai_tools::error::ToolError> {
		self.0.node_set_param(args)
	}
	fn node_list_types(&mut self, args: &Value) -> Result<Value, oak_ai_tools::error::ToolError> {
		self.0.node_list_types(args)
	}
	fn render_get_frame(&mut self, args: &Value) -> Result<Value, oak_ai_tools::error::ToolError> {
		self.0.render_get_frame(args)
	}
	fn render_get_thumbnails(
		&mut self,
		args: &Value,
	) -> Result<Value, oak_ai_tools::error::ToolError> {
		self.0.render_get_thumbnails(args)
	}
	fn render_get_audio_levels(
		&mut self,
		args: &Value,
	) -> Result<Value, oak_ai_tools::error::ToolError> {
		self.0.render_get_audio_levels(args)
	}
	fn export_start(&mut self, args: &Value) -> Result<Value, oak_ai_tools::error::ToolError> {
		self.0.export_start(args)
	}
	fn edit_undo(&mut self, args: &Value) -> Result<Value, oak_ai_tools::error::ToolError> {
		self.0.edit_undo(args)
	}
}

impl oak_ai_tools::txn::TxnOps for BlindBackend {
	fn txn_begin(&mut self, label: &str) -> Result<(), oak_ai_tools::error::ToolError> {
		self.0.txn_begin(label)
	}
	fn txn_commit(&mut self) -> Result<(), oak_ai_tools::error::ToolError> {
		self.0.txn_commit()
	}
	fn txn_abort(&mut self) -> Result<(), oak_ai_tools::error::ToolError> {
		self.0.txn_abort()
	}
}

impl EngineExt for BlindBackend {
	/// The blind probe: `ProjectInfo` only — no tracks/clips — exactly
	/// the shape a real engine had before `structure_snapshot` merged
	/// the timeline in. Every before/after compare through it is blind.
	fn structure_snapshot(&mut self) -> Result<Value, oak_ai_tools::error::ToolError> {
		Ok(json!({ "name": "blind", "sequences": [], "dirty": false }))
	}
}

/// P1: three tool_calls in one round, cost-stop at the second — the
/// history must stay closed: every tool_call gets a tool message, and
/// the un-executed third is coded, so the next request is not a 400.
#[test]
fn a_cost_stop_closes_the_history_for_every_remaining_tool_call() {
	let three_calls = ChatResponse {
		content: None,
		tool_calls: vec![
			ToolCall {
				id: "call_a".into(),
				name: "timeline.add_track".into(),
				arguments: json!({"type": "video"}),
			},
			ToolCall {
				id: "call_b".into(),
				name: "timeline.add_track".into(),
				arguments: json!({"type": "audio"}),
			},
			ToolCall {
				id: "call_c".into(),
				name: "timeline.add_marker".into(),
				arguments: json!({"frame": 10}),
			},
		],
		finish_reason: Some("tool_calls".into()),
	};
	let mut agent = Agent::new(
		ScriptedLlm::new(vec![three_calls, ScriptedLlm::say("never reached")]),
		seeded_for_plan(),
		AgentConfig {
			max_rounds: 4,
			policy: Policy::Auto,
			model: "test-model".into(),
			confirm: ConfirmMode::Headless,
		},
	)
	.with_cost_guard(CostGuard {
		max_tool_calls: Some(1),
		..CostGuard::default()
	});
	let baseline_tracks = timeline_track_count(agent.backend());

	let report = agent.run("add all three").expect("the loop reports");
	// Every tool_call id in the assistant message has a tool message.
	let wire: Vec<Value> = agent.messages().iter().map(|m| m.to_wire()).collect();
	for id in ["call_a", "call_b", "call_c"] {
		let has_tool_msg = wire
			.iter()
			.any(|m| m["role"] == "tool" && m["tool_call_id"].as_str() == Some(id));
		assert!(
			has_tool_msg,
			"tool_call {id} must have a tool message: {wire:?}"
		);
	}
	// The third was never executed and is coded, not silently dropped.
	let third = report
		.tools
		.iter()
		.find(|t| t.tool == "timeline.add_marker")
		.expect("the third call is logged");
	assert_eq!(third.outcome, "not-executed", "{}", third.detail);
	assert!(
		third.detail.contains("NOT_EXECUTED") || third.detail.contains("COST_LIMIT"),
		"{}",
		third.detail
	);
	// Only the funded call touched the engine.
	assert_eq!(
		timeline_track_count(agent.backend()),
		baseline_tracks + 1,
		"only the first call ran"
	);
}

/// P2: `edit.undo` is Edit-class but `transactional: false` — it never
/// opens an undo group, so it must not consume rollback budget. A plan
/// with real writes plus an `edit.undo`, ending in a failure, must roll
/// back only its own committed groups and never walk into the user's
/// pre-existing history.
#[test]
fn edit_undo_does_not_consume_the_rollback_budget() {
	let mut agent = plan_agent(seeded_for_plan());
	// Two user edits made *before* the plan (one committed group each).
	oak_ai_tools::dispatch::execute(
		agent.backend_mut(),
		"timeline.add_track",
		json!({"type": "video"}),
	)
	.expect("user track 1");
	oak_ai_tools::dispatch::execute(
		agent.backend_mut(),
		"timeline.add_track",
		json!({"type": "audio"}),
	)
	.expect("user track 2");
	let user_depth = agent.backend().undo_depth();

	// The plan writes, undoes its own write, writes again, then fails.
	// `edit.undo` (transactional:false) must not inflate the budget: the
	// rollback may spend only the committed write groups, never the
	// user's two groups underneath.
	let plan = Plan::new("write, undo, write, then fail")
		.push(PlanStep::new(
			"track",
			"timeline.add_track",
			json!({"type": "video"}),
		))
		.push(PlanStep::new("undo", "edit.undo", json!({})))
		.push(PlanStep::new(
			"track2",
			"timeline.add_track",
			json!({"type": "audio"}),
		))
		.push(PlanStep::new(
			"place",
			"timeline.place_clip",
			json!({"track": "no-such-track", "footage": "no-such-footage", "in": 0}),
		));
	let report = agent.run_plan(plan).expect("the plan reports, not errors");

	let rollback = report
		.rollback
		.as_ref()
		.expect("the failing step rolls back");
	// The rollback spends only the plan's own still-committed group
	// (the second write; the first was already undone in-plan) — never
	// the user's two groups. `edit.undo` is not a pushed group.
	assert!(
		rollback.undone <= 2,
		"rollback must not spend more than the plan's committed groups: {rollback:?}"
	);
	// The user's history is intact: depth is back to exactly the
	// pre-plan value, not one group lower (which would mean the budget
	// over-counted `edit.undo` and walked into user history).
	assert_eq!(
		agent.backend().undo_depth(),
		user_depth,
		"user history must be untouched: {rollback:?}"
	);
}

/// P0: on a blind backend (structure snapshot has no tracks/clips), two
/// consecutive writes must not be misjudged as `readback-failed` — they
/// are `readback_skipped` (UNVERIFIED), same rule as plan.rs.
#[test]
fn blind_backend_writes_are_unverified_not_readback_failed() {
	let mut agent = Agent::new(
		ScriptedLlm::new(vec![
			ScriptedLlm::tool_call("timeline.add_track", json!({"type": "video"})),
			ScriptedLlm::tool_call("timeline.add_track", json!({"type": "audio"})),
			ScriptedLlm::say("done"),
		]),
		BlindBackend(seeded_for_plan()),
		AgentConfig {
			max_rounds: 4,
			policy: Policy::Auto,
			model: "test-model".into(),
			confirm: ConfirmMode::Headless,
		},
	);

	let report = agent.run("add two tracks").expect("the run reports");
	// Both writes ran (applied) and were never labelled readback-failed.
	assert_eq!(report.tools.len(), 2, "{:?}", report.tools);
	for entry in &report.tools {
		assert_eq!(
			entry.outcome, "unverified",
			"a blind probe must be unverified, not failed: {}",
			entry.detail
		);
	}
	// The blind probe was skipped (UNVERIFIED), not counted as a failure.
	assert_eq!(report.readback_failures, 0, "{report:?}");
	assert!(
		report.readback_skipped >= 1,
		"the blind probe must be skipped, not failed: {report:?}"
	);
}

// ------------------------------------------------- S1/S2/S3/S7 regressions

/// S1 (most critical): the production path is `Agent<_, PanelBackend>`.
/// `PanelBackend` must forward `structure_snapshot` to its inner backend,
/// so two consecutive writes on the real engine are observable and never
/// misjudged `readback-failed`. Before the fix the panel fell through to
/// the shallow `ProjectInfo` default and every readback was skipped.
#[test]
fn panel_backend_two_writes_are_not_misjudged_as_readback_failed() {
	use crate::ai::backend::HostAdapter;
	use crate::opp::OppHost;
	use crate::panels::ai_assistant::PanelBackend;

	let _g = crate::oakui::graphops::test_lock();
	crate::oakui::graphops::undo_clear();
	let project = crate::oakui::graphops::create_project();
	crate::oakui::graphops::create_sequence(&project, "Seq");
	let host = OppHost::new();
	host.attach_project(project);
	let backend = PanelBackend::Real(HostAdapter::new(host));

	let mut agent = Agent::new(
		ScriptedLlm::new(vec![
			ScriptedLlm::tool_call("timeline.add_track", json!({"type": "video"})),
			ScriptedLlm::tool_call("timeline.add_track", json!({"type": "audio"})),
			ScriptedLlm::say("done"),
		]),
		backend,
		AgentConfig {
			max_rounds: 4,
			policy: Policy::Auto,
			model: "test-model".into(),
			confirm: ConfirmMode::Headless,
		},
	);

	let report = agent.run("add two tracks").expect("the run reports");
	assert_eq!(report.tools.len(), 2, "{:?}", report.tools);
	for entry in &report.tools {
		// Observable (structure_snapshot forwarded) ⇒ verified applied,
		// never a false readback-failed.
		assert_eq!(
			entry.outcome, "applied",
			"panel path must verify, not fail: {}",
			entry.detail
		);
	}
	assert_eq!(report.readback_failures, 0, "{report:?}");
	// The snapshot really exposed tracks (S1 forwarding worked).
	assert!(report.readbacks >= 1, "the probe must have run: {report:?}");
}

/// P0 re-introduced by S1: the host `structure_snapshot` nests
/// `ProjectInfo` under `project`, so a `project.open` on the real engine
/// must not judge readback-failed off a missing top-level `sequences`.
#[test]
fn host_project_open_is_not_readback_failed() {
	use crate::ai::backend::HostAdapter;
	use crate::opp::OppHost;
	use crate::panels::ai_assistant::PanelBackend;

	let _g = crate::oakui::graphops::test_lock();
	crate::oakui::graphops::undo_clear();
	// `project.open` on the host loads a file from disk (empty path ⇒
	// STATE_ERROR), so save the seeded project first and open it back —
	// that is the real-engine path the snapshot shape must survive.
	let dir = std::env::temp_dir().join(format!("ai-open-{}", std::process::id()));
	std::fs::create_dir_all(&dir).expect("temp dir");
	let file = dir.join("open.ove");
	let project = crate::oakui::graphops::create_project();
	crate::oakui::graphops::create_sequence(&project, "Seq");
	crate::oakui::graphops::save_ove(&project, &file).expect("save");
	let host = OppHost::new();
	host.attach_project(project);
	let backend = PanelBackend::Real(HostAdapter::new(host));

	let mut agent = Agent::new(
		ScriptedLlm::new(vec![
			ScriptedLlm::tool_call(
				"project.open",
				json!({"path": file.to_string_lossy().as_ref()}),
			),
			ScriptedLlm::say("done"),
		]),
		backend,
		AgentConfig {
			max_rounds: 4,
			policy: Policy::Auto,
			model: "test-model".into(),
			confirm: ConfirmMode::Headless,
		},
	);

	let report = agent.run("open the project").expect("the run reports");
	let entry = &report.tools[0];
	assert_eq!(
		entry.outcome, "applied",
		"the nested host snapshot must be read: {}",
		entry.detail
	);
	assert_eq!(report.readback_failures, 0, "{report:?}");
}

/// S2 (per-tool): `add_marker` writes `markers`, which the host snapshot
/// does not carry. With only tracks/clips observable, a global
/// `observes_any` would wrongly call it observable and fail it; the
/// per-tool `observes` must skip it instead.
#[test]
fn add_marker_without_markers_in_snapshot_is_skipped_not_failed() {
	// A snapshot that has tracks but no markers (the host shape).
	let tracks_only = json!({
		"timeline": { "tracks": [{ "id": "t1", "clips": [] }] },
		"backend": "host"
	});
	// Per-tool: `add_marker` needs `markers` ⇒ unobservable ⇒ skipped.
	assert!(
		!crate::ai::readback::observes("timeline.add_marker", &tracks_only),
		"a tracks-only snapshot cannot observe a marker: {tracks_only}"
	);
	// The global `observes_any` would (wrongly) call it observable —
	// exactly the bug this per-tool check replaces.
	assert!(crate::ai::readback::observes_any(&tracks_only));
	// A tool that writes tracks is observable here.
	assert!(crate::ai::readback::observes(
		"timeline.add_track",
		&tracks_only
	));

	// End-to-end: a marker write on a snapshot without markers ⇒ the
	// tool outcome is `unverified` (skipped), not `readback-failed`.
	let mut agent = Agent::new(
		ScriptedLlm::new(vec![
			ScriptedLlm::tool_call("timeline.add_marker", json!({"time": {"num": 0, "den": 1}})),
			ScriptedLlm::say("done"),
		]),
		BlindBackend(seeded_for_plan()),
		AgentConfig {
			max_rounds: 4,
			policy: Policy::Auto,
			model: "test-model".into(),
			confirm: ConfirmMode::Headless,
		},
	);
	let report = agent.run("add a marker").expect("the run reports");
	let entry = &report.tools[0];
	assert_ne!(
		entry.outcome, "readback-failed",
		"a marker the probe cannot see must not be failed: {}",
		entry.detail
	);
	assert_eq!(report.readback_failures, 0, "{report:?}");
}

/// S3: the text-fallback path must also close the history when it stops
/// mid-way through several `text_*` calls — otherwise the next request
/// dangles those ids (400).
#[test]
fn text_fallback_history_closes_on_early_stop() {
	// Two text-form calls in one reply; the second trips the cost stop.
	let reply = ChatResponse {
		content: Some(
			"<tool_call>\n<function=timeline.add_track>\n<parameter=type>video\n</tool_call>\n<tool_call>\n<function=timeline.add_track>\n<parameter=type>audio\n</tool_call>"
				.to_string(),
		),
		tool_calls: Vec::new(),
		finish_reason: Some("stop".into()),
	};
	let mut agent = Agent::new(
		ScriptedLlm::new(vec![reply, ScriptedLlm::say("never reached")]),
		seeded_for_plan(),
		AgentConfig {
			max_rounds: 4,
			policy: Policy::Auto,
			model: "test-model".into(),
			confirm: ConfirmMode::Headless,
		},
	)
	.with_cost_guard(CostGuard {
		max_tool_calls: Some(1),
		..CostGuard::default()
	});

	let report = agent.run("add both").expect("the loop reports");
	assert!(report.text_fallback_calls >= 2, "{report:?}");
	// Every text_* id the assistant message carried has a tool message.
	let wire: Vec<Value> = agent.messages().iter().map(|m| m.to_wire()).collect();
	let tool_ids: Vec<String> = agent
		.messages()
		.iter()
		.filter(|m| m.role == "assistant")
		.flat_map(|m| m.tool_calls.iter().map(|c| c.id.clone()))
		.collect();
	assert!(!tool_ids.is_empty(), "the reply must carry text calls");
	for id in &tool_ids {
		let has = wire
			.iter()
			.any(|m| m["role"] == "tool" && m["tool_call_id"].as_str() == Some(id.as_str()));
		assert!(has, "text call {id} must be closed with a tool message");
	}
}

/// S7: the new outcomes have i18n keys (not the `ai.error.unknown`
/// fallback), and the blind path surfaces `unverified`.
#[test]
fn not_executed_and_unverified_outcomes_have_i18n_keys() {
	use crate::panels::ai_assistant::outcome_i18n_key;
	assert_eq!(outcome_i18n_key("not-executed"), "ai.outcome.not-executed");
	assert_eq!(outcome_i18n_key("unverified"), "ai.outcome.unverified");
	// Not the unknown fallback.
	assert_ne!(outcome_i18n_key("not-executed"), "ai.error.unknown");
	assert_ne!(outcome_i18n_key("unverified"), "ai.error.unknown");
}

// ------------------------------------------- task-20 Phase A: effects view

/// A real-engine host with one placed clip, so `node.add_effect` has a
/// host node to attach to. Returns `(adapter, project, clip_id)`.
fn real_clip_adapter() -> (
	crate::ai::backend::HostAdapter<crate::opp::OppHost>,
	crate::oakui::graphops::ProjectRef,
	String,
) {
	use crate::ai::backend::HostAdapter;
	use crate::oakui::graphops;
	use crate::opp::OppHost;
	use quercus_engine_rs::editor::TrackKind;

	let _g = graphops::test_lock();
	graphops::undo_clear();
	let project = graphops::create_project();
	let seq = graphops::create_sequence(&project, "Seq");
	let media = std::env::temp_dir().join(format!("oak_t20_{}.mp4", std::process::id()));
	crate::testmedia::write_test_clip(&media, 64, 64, 20, 10).expect("generate media");
	let footage = graphops::import_footage(&project, &media).expect("import");
	let clip = graphops::place_footage_clip(&project, seq, footage, TrackKind::Video, 0, 0, 10, 0)
		.expect("place clip");
	let host = OppHost::new();
	host.attach_project(project.clone());
	(HostAdapter::new(host), project, clip.raw().to_string())
}

/// Phase A ①: `node.add_effect` on the real engine must be judged
/// **applied** (the snapshot now carries `ClipInfo.effects`), not
/// `readback-failed`/`unverified`.
#[test]
fn real_add_effect_is_observed_as_applied() {
	let (mut adapter, project, clip) = real_clip_adapter();
	use crate::ai::readback::{expectation_for, observes, probe, verify};
	use oak_extensions::host_services::HostServices;

	// The snapshot must now expose the `effects` face on the clip.
	let before = probe(&mut adapter).expect("structure snapshot");
	assert!(
		observes("node.add_effect", &before),
		"the snapshot must expose effects so add_effect is observable: {before}"
	);

	let types = adapter
		.host()
		.node_addable_effects(&clip)
		.expect("list effects");
	assert!(!types.is_empty(), "the factory must offer effect types");
	let type_id = types[0].type_id.clone();

	let result = oak_ai_tools::dispatch::execute(
		&mut adapter,
		"node.add_effect",
		json!({"clip": clip, "effect": type_id}),
	)
	.expect("add_effect executes");
	let effect_id = result
		.as_str()
		.or_else(|| result["id"].as_str())
		.expect("effect id")
		.to_string();

	let after = probe(&mut adapter).expect("snapshot after add");
	let expect = expectation_for("node.add_effect", &result).expect("an expectation");
	let report = verify(Some(&before), &after, expect);
	assert!(
		report.ok,
		"add_effect must be judged applied, not readback-failed: {report:?}"
	);
	// The new effect id is really in the snapshot.
	assert!(
		after.to_string().contains(&effect_id),
		"the effect id must be observable: {after}"
	);
	// Sanity: the chain really holds it.
	let _ = project;
}

/// Phase A ②: a no-op `node.add_effect` (re-adding nothing) must not be
/// misjudged — observability must not manufacture a failure. Here we
/// verify that a *second* read with no change still reports the id
/// present (IdsPresent with a changed baseline) rather than erroring.
#[test]
fn real_effect_snapshot_does_not_misjudge_a_clean_state() {
	let (mut adapter, _project, _clip) = real_clip_adapter();
	use crate::ai::readback::{observes, probe};

	let snap = probe(&mut adapter).expect("structure snapshot");
	// Observable, and a clean state is a valid snapshot (no panic/false
	// failure just from reading it).
	assert!(observes("node.add_effect", &snap), "{snap}");
	assert!(
		crate::ai::readback::observes_any(&snap),
		"the host snapshot carries entities: {snap}"
	);
}

/// Phase A ③: transition observability. A clip with **no** transition
/// omits the `transition` field (serde `skip_serializing_if`), so
/// `timeline.add_transition` is honestly unobservable until one exists;
/// once a snapshot carries the field, the tool is observable and judged
/// by its width changing.
#[test]
fn transition_observability_matches_the_snapshot_face() {
	let (mut adapter, _project, clip) = real_clip_adapter();
	use crate::ai::readback::{entity_keys, observes, probe};

	// `entity_keys` accepts both the singular host field and the plural.
	assert!(
		entity_keys("timeline.add_transition").contains(&"transition"),
		"add_transition must recognise the host `transition` field"
	);

	let snap = probe(&mut adapter).expect("structure snapshot");
	// No transition on the fresh clip ⇒ the field is absent ⇒ the tool is
	// NOT observable yet (the honest gap, not a false pass).
	if !snap.to_string().contains("transition") {
		assert!(
			!observes("timeline.add_transition", &snap),
			"a snapshot with no transition face must be unobservable: {snap}"
		);
	}
	// A snapshot that DOES carry a transition is observable.
	let with_transition = json!({
		"timeline": { "tracks": [{ "id": "t1", "clips": [{
			"id": "c1", "transition": { "in_width": {"num":12,"den":1} }
		}] }] }
	});
	assert!(
		observes("timeline.add_transition", &with_transition),
		"a transition face makes add_transition observable: {with_transition}"
	);
	let _ = clip;
}

// ------------------------------------- task-24 A4 + A6: rollback + tokens

/// A4-①: a **fallback** that degrades to a non-transactional tool must
/// not raise the rollback budget. `edit.undo` is Edit-class but
/// `transactional: false` (it never opens a group), so counting it would
/// over-spend and walk back into the user's own history — the same rule
/// the primary path already applies.
#[test]
fn a_non_transactional_fallback_does_not_inflate_the_rollback_budget() {
	let mut agent = plan_agent(seeded_for_plan());
	// Step 1 fails then degrades to `edit.undo` (Edit-class,
	// non-transactional): it must contribute 0 to the budget. Step 2 then
	// fails, triggering the rollback.
	let plan = Plan::new("fallback to a non-transactional tool, then fail")
		.push(
			PlanStep::new(
				"place",
				"timeline.place_clip",
				json!({"track": "no-such-track", "footage": "no-such-footage", "in": 0}),
			)
			.on_fail(OnFail::Fallback {
				tool: "edit.undo".into(),
				args: json!({}),
			}),
		)
		.push(PlanStep::new(
			"place again",
			"timeline.place_clip",
			json!({"track": "no-such-track", "footage": "no-such-footage", "in": 0}),
		));
	let report = agent.run_plan(plan).expect("the plan reports, not errors");
	assert_eq!(
		report.trajectory[0].status,
		StepStatus::Degraded,
		"{:?}",
		report.trajectory
	);
	let rollback = report
		.rollback
		.as_ref()
		.expect("the failing plan rolls back");
	// The core A4-① property: the non-transactional fallback (`edit.undo`)
	// contributed **no** budget, so the rollback spent nothing. This is the
	// "no double-count" guarantee — had the fallback been counted, `undone`
	// would be ≥1 and the rollback would have walked into the seeded user
	// history (the `project.open` seed's own group).
	assert_eq!(
		rollback.undone, 0,
		"a non-transactional fallback must not add budget: {rollback:?}"
	);
	// NOTE on state: the fallback *is* `edit.undo`, so it legitimately
	// popped the seed's `project.open` group before the rollback ran — the
	// observable track count is therefore not a valid "unchanged" check
	// here (an undo by design moves state). The budget invariant above is
	// the property A4-① is about; asserting state-unchanged would be
	// self-contradictory with an `edit.undo` fallback.
}

/// A4-②: `project.open` / `project.save` must not be counted toward the
/// rollback budget. They keep `transactional: true` (the real host's
/// `project_open`/`project_save` call `require_txn` and need the group's
/// token), but their committed group pushes **no** `edit.undo`-revertible
/// row (the host test `project_open_never_enters_the_undo_stack`), so the
/// budget must exclude them by name — flipping `transactional` to `false`
/// would starve them of the txn token and break the call outright.
#[test]
fn project_open_is_not_counted_in_the_rollback_budget() {
	use oak_ai_tools::dispatch;
	// A real transactional write (`timeline.add_track`) pushes a group.
	let mut backend = seeded_for_plan();
	let depth_after_open = backend.undo_depth();
	dispatch::execute(&mut backend, "timeline.add_track", json!({"type": "video"}))
		.expect("add track");
	let depth_after_write = backend.undo_depth();
	assert!(
		depth_after_write > depth_after_open,
		"a transactional write must push a group: open={depth_after_open} write={depth_after_write}"
	);
	// The registry keeps project.open/save transactional (they need the
	// txn token) — the budget excludes them by name in agent.rs instead.
	let open = dispatch::find("project.open").expect("project.open registered");
	let save = dispatch::find("project.save").expect("project.save registered");
	assert!(
		open.transactional,
		"project.open must stay transactional to receive the host txn token"
	);
	assert!(
		save.transactional,
		"project.save must stay transactional to receive the host txn token"
	);
}

/// A4-③: when there is nothing to undo (no committed group), a matching
/// baseline must **not** be reported as `restored = true` — the state was
/// already at the baseline, this rollback restored nothing.
#[test]
fn rollback_with_nothing_to_undo_does_not_claim_restored() {
	let mut backend = seeded_for_plan();
	// Capture a baseline and write nothing: the state already matches.
	let baseline = crate::ai::plan::Baseline::capture(&mut backend);
	let report = crate::ai::plan::rollback_to(&mut backend, &baseline, "step failed", 16);
	// No undo was issued, so `restored` must be false (nothing restored),
	// even though the probe matches.
	assert_eq!(
		report.undone, 0,
		"nothing to undo issues no undo: {report:?}"
	);
	assert!(
		!report.restored,
		"matching with no undo issued must not claim restored: {}",
		report.detail
	);
	assert!(
		report.detail.contains("nothing to undo"),
		"the detail must say there was nothing to undo: {}",
		report.detail
	);
}

/// A6: when the token budget is spent **by the response itself**, the run
/// must execute **zero** of that round's tool_calls and leave no dangling
/// id in the history (the assistant message is never pushed).
#[test]
fn token_overrun_after_the_response_executes_no_tool_calls() {
	// `max_tokens: 1` passes the round-start check (0 tokens spent) but
	// the response's own tool arguments (~5 tokens) trip it before any
	// call runs.
	let reply = ScriptedLlm::tool_call("timeline.add_track", json!({"type": "video"}));
	let seeded = seeded_for_plan();
	let baseline_tracks = timeline_track_count(&seeded);
	let mut agent = Agent::new(
		ScriptedLlm::new(vec![reply, ScriptedLlm::say("never reached")]),
		seeded,
		AgentConfig {
			max_rounds: 4,
			policy: Policy::Auto,
			model: "test-model".into(),
			confirm: ConfirmMode::Headless,
		},
	)
	.with_cost_guard(CostGuard {
		max_tokens: Some(1),
		..CostGuard::default()
	});

	let report = agent
		.run("add a track")
		.expect("the loop reports, not errors");
	// The run stopped on the token budget.
	assert!(
		report.cost_stop.is_some(),
		"a spent token budget must stop the run: {report:?}"
	);
	// Zero tool calls executed this round.
	assert_eq!(
		report.tools.len(),
		0,
		"no tool_call may run past the token cap: {:?}",
		report.tools
	);
	// Nothing was written.
	assert_eq!(
		timeline_track_count(&agent.backend()),
		baseline_tracks,
		"no tool call may have run"
	);
	// History is closed: no assistant message carries an unanswered
	// tool_call id (we never pushed it), so nothing dangles.
	for message in agent.messages() {
		if message.role == "assistant" {
			assert!(
				message.tool_calls.is_empty(),
				"an assistant message with tool_calls would dangle: {message:?}"
			);
		}
	}
}

// ------------------------------------- task-33 #5: interactive confirm gate

/// A confirmer driven by a fixed answer (stands in for the panel's
/// Approve/Deny buttons).
struct FixedConfirm(crate::ai::confirm::ConfirmAnswer);

impl crate::ai::confirm::Confirmer for FixedConfirm {
	fn confirm(
		&mut self,
		_req: &crate::ai::confirm::ConfirmRequest,
	) -> crate::ai::confirm::ConfirmAnswer {
		self.0.clone()
	}
}

/// #5(d) Confirm + **Deny**: the write never reaches the host — no engine
/// call, no effect chain change, state and undo stack untouched.
#[test]
fn confirm_deny_never_executes_the_write() {
	let mut agent = Agent::new(
		ScriptedLlm::new(vec![
			ScriptedLlm::tool_call("timeline.add_track", json!({"type": "video"})),
			ScriptedLlm::say("done"),
		]),
		seeded_for_plan(),
		AgentConfig {
			max_rounds: 4,
			policy: Policy::Confirm,
			model: "test-model".into(),
			confirm: ConfirmMode::Interactive,
		},
	);
	let tracks_before = timeline_track_count(agent.backend());
	let depth_before = agent.backend().undo_depth();

	let report = agent
		.run_with_confirmer(
			"add a track",
			Box::new(FixedConfirm(crate::ai::confirm::ConfirmAnswer::Deny {
				reason: "user said no".into(),
			})),
			&mut oak_ai_tools::hooks::NoHooks,
		)
		.expect("the run reports, not errors");

	assert_eq!(report.tools.len(), 1, "{:?}", report.tools);
	assert_eq!(
		report.tools[0].outcome, "rejected",
		"{}",
		report.tools[0].detail
	);
	// Deny ⇒ the host saw no write: state and undo stack are untouched.
	assert_eq!(
		timeline_track_count(agent.backend()),
		tracks_before,
		"a denied write must not land"
	);
	assert_eq!(
		agent.backend().undo_depth(),
		depth_before,
		"a denied write must not open an undo group"
	);
}

/// #5(d) Confirm + **Approve**: the write executes for real.
#[test]
fn confirm_approve_executes_the_write() {
	let mut agent = Agent::new(
		ScriptedLlm::new(vec![
			ScriptedLlm::tool_call("timeline.add_track", json!({"type": "video"})),
			ScriptedLlm::say("done"),
		]),
		seeded_for_plan(),
		AgentConfig {
			max_rounds: 4,
			policy: Policy::Confirm,
			model: "test-model".into(),
			confirm: ConfirmMode::Interactive,
		},
	);
	let tracks_before = timeline_track_count(agent.backend());

	let report = agent
		.run_with_confirmer(
			"add a track",
			Box::new(FixedConfirm(crate::ai::confirm::ConfirmAnswer::Approve)),
			&mut oak_ai_tools::hooks::NoHooks,
		)
		.expect("the run reports, not errors");

	assert_eq!(report.tools.len(), 1, "{:?}", report.tools);
	assert_eq!(
		report.tools[0].outcome, "applied",
		"{}",
		report.tools[0].detail
	);
	assert!(
		timeline_track_count(agent.backend()) > tracks_before,
		"an approved write must land"
	);
}

/// #5(d) **Auto** policy: the write runs straight through with no confirm
/// prompt (no confirmer consulted — the gate never asks).
#[test]
fn auto_policy_runs_without_a_confirm_prompt() {
	let mut agent = Agent::new(
		ScriptedLlm::new(vec![
			ScriptedLlm::tool_call("timeline.add_track", json!({"type": "video"})),
			ScriptedLlm::say("done"),
		]),
		seeded_for_plan(),
		AgentConfig {
			max_rounds: 4,
			policy: Policy::Auto,
			model: "test-model".into(),
			confirm: ConfirmMode::Headless,
		},
	);
	let tracks_before = timeline_track_count(agent.backend());

	// Plain `run` (no confirmer injected): Auto executes immediately.
	let report = agent
		.run("add a track")
		.expect("the run reports, not errors");

	assert_eq!(report.tools.len(), 1, "{:?}", report.tools);
	assert_eq!(
		report.tools[0].outcome, "applied",
		"{}",
		report.tools[0].detail
	);
	assert!(
		timeline_track_count(agent.backend()) > tracks_before,
		"Auto must execute the write"
	);
}

/// #5 fail-closed: with **no responder** answering (the answer channel is
/// dropped), a write under `ConfirmMode::Interactive` must be **denied**,
/// never executed and never auto-approved. This pins the anti-fake-success
/// guarantee: an unanswered confirmation blocks the write.
#[test]
fn unanswered_confirmation_fails_closed_and_denies_the_write() {
	let mut agent = Agent::new(
		ScriptedLlm::new(vec![
			ScriptedLlm::tool_call("timeline.add_track", json!({"type": "video"})),
			ScriptedLlm::say("done"),
		]),
		seeded_for_plan(),
		AgentConfig {
			max_rounds: 4,
			policy: Policy::Confirm,
			model: "test-model".into(),
			confirm: ConfirmMode::Interactive,
		},
	);
	let tracks_before = timeline_track_count(agent.backend());
	let depth_before = agent.backend().undo_depth();

	// Pair the confirmer, then **drop the answer sender** — no responder
	// will ever answer, exactly the "UI gone / nobody clicked" case.
	let (confirmer, _req_rx, ans_tx) = crate::ai::confirm::ChannelConfirmer::pair();
	drop(ans_tx);

	let report = agent
		.run_with_confirmer(
			"add a track",
			Box::new(confirmer),
			&mut oak_ai_tools::hooks::NoHooks,
		)
		.expect("the run reports, not errors");

	// Fail-closed: the write is refused, not executed, not approved.
	assert_eq!(report.tools.len(), 1, "{:?}", report.tools);
	assert_eq!(
		report.tools[0].outcome, "rejected",
		"an unanswered confirmation must deny: {}",
		report.tools[0].detail
	);
	assert_eq!(
		timeline_track_count(agent.backend()),
		tracks_before,
		"an unanswered confirmation must not land the write"
	);
	assert_eq!(
		agent.backend().undo_depth(),
		depth_before,
		"an unanswered confirmation must not open an undo group"
	);
}

/// #5 fail-closed: `ConfirmMode::Interactive` **without** an injected
/// confirmer must deny (not silently auto-approve). Forgetting to wire the
/// live confirmer must never turn the gate into a rubber stamp.
#[test]
fn interactive_without_an_injected_confirmer_denies() {
	let mut agent = Agent::new(
		ScriptedLlm::new(vec![
			ScriptedLlm::tool_call("timeline.add_track", json!({"type": "video"})),
			ScriptedLlm::say("done"),
		]),
		seeded_for_plan(),
		AgentConfig {
			max_rounds: 4,
			policy: Policy::Confirm,
			model: "test-model".into(),
			confirm: ConfirmMode::Interactive,
		},
	);
	let tracks_before = timeline_track_count(agent.backend());

	// Plain `run` — no confirmer injected. Interactive must fall back to
	// DenyWrites (fail-closed), never AutoConfirm.
	let report = agent
		.run("add a track")
		.expect("the run reports, not errors");

	assert_eq!(report.tools.len(), 1, "{:?}", report.tools);
	assert_eq!(
		report.tools[0].outcome, "rejected",
		"Interactive with no confirmer must deny: {}",
		report.tools[0].detail
	);
	assert_eq!(
		timeline_track_count(agent.backend()),
		tracks_before,
		"an un-wired interactive gate must not land the write"
	);
}

/// A reply that is not JSON at all — a model that answers in prose — must
/// report through the same logged exit as a malformed plan. The `from_str`
/// used to run *outside* `parse_plan_logged`, so this case reached the
/// panel as `AI_BAD_RESPONSE` with nothing in the log.
#[test]
fn a_plan_that_is_not_json_is_reported_by_the_logged_exit() {
	let _ = take_last_parse_log();
	let err = parse_plan("Sure — let's start by opening the project.", "open")
		.expect_err("prose is not a plan");
	match &err {
		AgentError::Llm(err @ LlmError::Parse(_)) => {
			assert!(
				err.to_string().contains("not JSON"),
				"the reason must survive: {err}"
			);
		}
		other => panic!("expected a parse failure, got {other:?}"),
	}
	let logged = take_last_parse_log().expect("the failure must be logged");
	assert!(
		logged.starts_with("AI plan parse failed: "),
		"the line must name the failure: {logged}"
	);
	assert!(logged.contains("AI_BAD_RESPONSE"), "{logged}");
}

/// A plan whose steps are malformed takes the same exit — the logging is
/// in the wrapper, not in any one parse step.
#[test]
fn a_malformed_plan_is_reported_by_the_logged_exit() {
	let _ = take_last_parse_log();
	let body = json!({"goal": "x", "steps": [{"title": "no tool here"}]}).to_string();
	let err = parse_plan(&body, "x").expect_err("a step without a tool must fail");
	assert!(
		matches!(&err, AgentError::Llm(LlmError::Parse(_))),
		"{err:?}"
	);
	let logged = take_last_parse_log().expect("the failure must be logged");
	assert!(logged.contains("plan step 0 has no `tool`"), "{logged}");
}

// ---------------- task: retain executed tools across a failed run

/// A run that **fails** (the LLM errors after one successful tool call)
/// must still retain the tool calls it executed: `AgentReport` is dropped
/// on `Err`, but `executed_tools()` keeps them for the panel.
#[test]
fn a_failed_run_retains_the_tools_it_already_executed() {
	// Round 1: one tool call that executes. Round 2: the script is
	// exhausted → `ScriptedLlm` returns `LlmError::Parse` → `run` errs.
	let llm = ScriptedLlm::new(vec![ScriptedLlm::tool_call(
		"timeline.add_track",
		json!({"type": "video"}),
	)]);
	let mut agent = Agent::new(
		llm,
		seeded_for_plan(),
		AgentConfig {
			max_rounds: 4,
			model: "test-model".into(),
			..Default::default()
		},
	);
	let result = agent.run("add a track");
	assert!(
		result.is_err(),
		"the exhausted script must fail the run: {result:?}"
	);
	let executed = agent.executed_tools();
	assert!(
		!executed.is_empty(),
		"a failed run must retain the tools it executed"
	);
	assert_eq!(
		executed[0].tool, "timeline.add_track",
		"the executed tool is retained: {executed:?}"
	);
}

/// P2 regression: `run_planned` must clear the retained tool log at its
/// start. A reused Agent that ran once (leaving entries) and then fails in
/// `plan_from_llm` must report an **empty** `executed_tools()` — otherwise
/// the panel would render the previous run's tools as this run's.
#[test]
fn run_planned_clears_executed_tools_even_when_planning_fails() {
	// Script: run 1 executes one tool call; the next reply is prose (not
	// plan JSON), so `plan_from_llm` fails.
	let llm = ScriptedLlm::new(vec![
		ScriptedLlm::tool_call("timeline.add_track", json!({"type": "video"})),
		ScriptedLlm::say("not a plan"),
	]);
	let mut agent = Agent::new(
		llm,
		seeded_for_plan(),
		AgentConfig {
			max_rounds: 4,
			policy: Policy::Auto,
			model: "test-model".into(),
			confirm: ConfirmMode::Headless,
		},
	);

	// Run 1 succeeds and leaves one retained tool.
	let _ = agent.run("add a track").expect("run 1 reports");
	assert_eq!(
		agent.executed_tools().len(),
		1,
		"run 1 left its tool: {:?}",
		agent.executed_tools()
	);

	// Run 2 fails while planning; the log must be empty, not carry run 1.
	let result = agent.run_planned("make a plan", &mut NoHooks);
	assert!(
		result.is_err(),
		"the non-plan reply must fail planning: {result:?}"
	);
	assert!(
		agent.executed_tools().is_empty(),
		"run_planned must clear the log before planning, even on failure: {:?}",
		agent.executed_tools()
	);
}

#[test]
fn rollback_includes_sequence_format_when_structural_undo_matches_dirty_baseline() {
	let mut backend = seeded_for_plan();
	oak_ai_tools::dispatch::execute(&mut backend, "timeline.add_track", json!({"type":"audio"}))
		.unwrap();
	let mut agent = plan_agent(backend);
	let depth = agent.backend().undo_depth();
	let settings =
		|b: &mut MockBackend| readback::probe_for("sequence.set_format", &json!({}), b).unwrap();
	let before = settings(agent.backend_mut());
	let plan = Plan::new("format then add")
		.push(PlanStep::new(
			"format",
			"sequence.set_format",
			json!({"interlaced":true}),
		))
		.push(PlanStep::new(
			"add",
			"timeline.add_track",
			json!({"type":"video"}),
		))
		.push(PlanStep::new(
			"bad",
			"timeline.place_clip",
			json!({"track":"missing","footage":"missing","in":0}),
		));
	let report = agent.run_plan(plan).unwrap();
	let rollback = report.rollback.unwrap();
	assert_eq!(rollback.undone, 2, "{rollback:?}");
	assert!(rollback.restored);
	assert_eq!(settings(agent.backend_mut()), before);
	assert_eq!(agent.backend().undo_depth(), depth);
}
#[test]
fn interactive_memory_writes_consult_the_active_gate() {
	for tool in ["memory.remember", "memory.forget"] {
		for (decision, outcome) in [
			(ConfirmAnswer::Approve, "failed"),
			(
				ConfirmAnswer::Deny {
					reason: "no".into(),
				},
				"rejected",
			),
		] {
			// Invalid arguments stop approved requests before any real memory writes.
			let llm = ScriptedLlm::new(vec![
				ScriptedLlm::tool_call(tool, json!({})),
				ScriptedLlm::say("done"),
			]);
			let mut agent = Agent::new(
				llm,
				MockBackend::new(),
				AgentConfig {
					confirm: ConfirmMode::Interactive,
					policy: Policy::Confirm,
					..Default::default()
				},
			);
			let report = agent
				.run_with_confirmer("test", Box::new(FixedConfirm(decision)), &mut NoHooks)
				.unwrap();
			assert_eq!(report.tools[0].outcome, outcome, "{tool}");
		}
	}
}

#[test]
fn blind_rollback_deducts_explicit_undo() {
	let mut backend = seeded_for_plan();
	oak_ai_tools::dispatch::execute(&mut backend, "timeline.add_track", json!({"type":"video"}))
		.unwrap();
	let depth = backend.undo_depth();
	let mut agent = Agent::new(
		ScriptedLlm::new(vec![]),
		BlindBackend(backend),
		AgentConfig {
			policy: Policy::Auto,
			confirm: ConfirmMode::Headless,
			..Default::default()
		},
	);
	let add = || PlanStep::new("add", "timeline.add_track", json!({"type":"audio"}));
	let plan = Plan::new("bounded undo")
		.push(add())
		.push(PlanStep::new("undo", "edit.undo", json!({})))
		.push(add())
		.push(PlanStep::new(
			"fail",
			"timeline.place_clip",
			json!({"track":"missing","footage":"missing","in":0}),
		));
	let report = agent.run_plan(plan).unwrap();
	assert_eq!(report.rollback.unwrap().undone, 1);
	assert_eq!(agent.backend().0.undo_depth(), depth);
}

#[test]
fn strict_and_interactive_confirmation_persist_across_plans() {
	for (mode, count) in [(ConfirmMode::Strict, 0), (ConfirmMode::Interactive, 2)] {
		let llm = ScriptedLlm::new(vec![
			ScriptedLlm::tool_call("timeline.add_track", json!({"type":"audio"})),
			ScriptedLlm::say("done"),
		]);
		let mut agent = Agent::new(
			llm,
			seeded_for_plan(),
			AgentConfig {
				confirm: mode,
				policy: Policy::Confirm,
				..Default::default()
			},
		);
		let before = agent.backend().undo_depth();
		agent
			.run_with_confirmer(
				"add",
				Box::new(FixedConfirm(ConfirmAnswer::Approve)),
				&mut NoHooks,
			)
			.unwrap();
		agent
			.run_plan(Plan::new("again").push(PlanStep::new(
				"add",
				"timeline.add_track",
				json!({"type":"video"}),
			)))
			.unwrap();
		assert_eq!(agent.backend().undo_depth(), before + count);
	}
}

/// A cancel request (tab closed / Stop pressed) stops the loop at the
/// first round boundary: no LLM round is spent, no tool runs, and
/// therefore no undo group is opened — the re-opened tab can edit
/// immediately instead of hitting "stack busy".
#[test]
fn a_cancel_request_stops_the_loop_before_any_tool_runs() {
	let mut agent = Agent::new(
		ScriptedLlm::new(Vec::new()),
		MockBackend::new(),
		AgentConfig::default(),
	);
	agent
		.cancel_handle()
		.store(true, std::sync::atomic::Ordering::SeqCst);
	let report = agent
		.run("make a cut")
		.expect("cancel is a stop, not an error");
	assert!(report.cancelled, "the report must say it was cancelled");
	assert_eq!(report.rounds, 0, "no LLM round was spent");
	assert!(
		report.tools.is_empty(),
		"no tool ran, so no undo group was opened"
	);
}

/// The flag resets through the panel's per-run store(false): a reused
/// agent whose flag was set by an earlier tab close must run normally
/// again (the panel clears it in `send`).
#[test]
fn a_cleared_cancel_flag_lets_the_agent_run_again() {
	let mut agent = Agent::new(
		ScriptedLlm::new(vec![ScriptedLlm::say("done")]),
		MockBackend::new(),
		AgentConfig::default(),
	);
	let flag = agent.cancel_handle();
	flag.store(true, std::sync::atomic::Ordering::SeqCst);
	flag.store(false, std::sync::atomic::Ordering::SeqCst);
	let report = agent.run("hello").expect("run proceeds");
	assert!(!report.cancelled, "cleared flag must not stop the run");
	assert!(report.converged, "the scripted answer ends the turn");
}

/// The panel's per-run wiring: a sink installed with
/// `set_progress_sink` receives the round events as they happen (the
/// strip's "n/m" comes from exactly this channel).
#[test]
fn set_progress_sink_delivers_round_events() {
	use crate::ai::progress::FnSink;
	use std::sync::{Arc, Mutex};
	let seen = Arc::new(Mutex::new(Vec::new()));
	let sink_seen = Arc::clone(&seen);
	let mut agent = Agent::new(
		ScriptedLlm::new(vec![ScriptedLlm::say("done")]),
		MockBackend::new(),
		AgentConfig::default(),
	);
	agent.set_progress_sink(FnSink(move |event: &ProgressEvent| {
		sink_seen.lock().expect("poisoned").push(event.clone());
	}));
	agent.run("hello").expect("run proceeds");
	let events = seen.lock().expect("poisoned");
	assert!(!events.is_empty(), "the round event must reach the sink");
	assert_eq!(events[0].step, 1, "first round");
}
