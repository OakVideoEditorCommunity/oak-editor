//! Track Audio Effects modal content: per-audio-track effect chain editor with
//! multi-track staging and explicit Ducking sidechain track routing.

use super::*;
use crate::oakui::engine::{AudioTrackInfo, TrackAudioEdit};
use quercus_engine_rs::editor::TrackAudioEffect;

const DUCKING_TYPE_ID: &str = "org.olivevideoeditor.Olive.ducking";
const CONTROL_TRACK_SELECTOR: usize = 300;
const CONTROL_ADD_PICKER: usize = 301;
const CONTROL_ROW_START: usize = 320;
const CONTROL_ROW_STRIDE: usize = 12;

struct TrackParamSpec {
	input: &'static str,
	label: &'static str,
	min: f64,
	max: f64,
	step: f64,
	default: f64,
}

struct TrackEffectSpec {
	id: &'static str,
	name: &'static str,
	params: &'static [TrackParamSpec],
}

const TRACK_EFFECTS: &[TrackEffectSpec] = &[
	TrackEffectSpec {
		id: "org.olivevideoeditor.Olive.volume",
		name: "audio.props.volume",
		params: &[TrackParamSpec {
			input: "volume_in",
			label: "audio.props.volume",
			min: 0.0,
			max: 4.0,
			step: 0.05,
			default: 1.0,
		}],
	},
	TrackEffectSpec {
		id: "org.olivevideoeditor.Olive.pan",
		name: "audio.props.pan",
		params: &[TrackParamSpec {
			input: "panning_in",
			label: "audio.props.pan_value",
			min: -1.0,
			max: 1.0,
			step: 0.05,
			default: 0.0,
		}],
	},
	TrackEffectSpec {
		id: "org.olivevideoeditor.Olive.eq",
		name: "track_audio.effect.eq",
		params: &[
			TrackParamSpec {
				input: "low_gain_db",
				label: "audio.props.eq_low",
				min: -24.0,
				max: 24.0,
				step: 1.0,
				default: 0.0,
			},
			TrackParamSpec {
				input: "mid_gain_db",
				label: "audio.props.eq_mid",
				min: -24.0,
				max: 24.0,
				step: 1.0,
				default: 0.0,
			},
			TrackParamSpec {
				input: "high_gain_db",
				label: "audio.props.eq_high",
				min: -24.0,
				max: 24.0,
				step: 1.0,
				default: 0.0,
			},
		],
	},
	TrackEffectSpec {
		id: "org.olivevideoeditor.Olive.compressor",
		name: "audio.props.compressor",
		params: &[
			TrackParamSpec {
				input: "threshold_db",
				label: "audio.props.comp_threshold",
				min: -80.0,
				max: 0.0,
				step: 1.0,
				default: -24.0,
			},
			TrackParamSpec {
				input: "ratio",
				label: "audio.props.comp_ratio",
				min: 1.0,
				max: 40.0,
				step: 0.1,
				default: 4.0,
			},
			TrackParamSpec {
				input: "attack_ms",
				label: "audio.props.comp_attack",
				min: 0.1,
				max: 1000.0,
				step: 0.1,
				default: 10.0,
			},
			TrackParamSpec {
				input: "release_ms",
				label: "audio.props.comp_release",
				min: 1.0,
				max: 5000.0,
				step: 1.0,
				default: 100.0,
			},
			TrackParamSpec {
				input: "makeup_db",
				label: "audio.props.comp_makeup",
				min: -24.0,
				max: 24.0,
				step: 1.0,
				default: 0.0,
			},
		],
	},
	TrackEffectSpec {
		id: "org.olivevideoeditor.Olive.limiter",
		name: "track_audio.effect.limiter",
		params: &[
			TrackParamSpec {
				input: "ceiling_db",
				label: "audio.props.limiter_ceiling",
				min: -60.0,
				max: 0.0,
				step: 0.1,
				default: -1.0,
			},
			TrackParamSpec {
				input: "release_ms",
				label: "audio.props.limiter_release",
				min: 1.0,
				max: 5000.0,
				step: 1.0,
				default: 50.0,
			},
		],
	},
	TrackEffectSpec {
		id: "org.olivevideoeditor.Olive.gate",
		name: "track_audio.effect.gate",
		params: &[
			TrackParamSpec {
				input: "threshold_db",
				label: "audio.props.gate_threshold",
				min: -100.0,
				max: 0.0,
				step: 1.0,
				default: -40.0,
			},
			TrackParamSpec {
				input: "attack_ms",
				label: "audio.props.gate_attack",
				min: 0.1,
				max: 1000.0,
				step: 0.1,
				default: 5.0,
			},
			TrackParamSpec {
				input: "release_ms",
				label: "audio.props.gate_release",
				min: 1.0,
				max: 5000.0,
				step: 1.0,
				default: 100.0,
			},
			TrackParamSpec {
				input: "hold_ms",
				label: "audio.props.gate_hold",
				min: 0.0,
				max: 5000.0,
				step: 1.0,
				default: 20.0,
			},
		],
	},
	TrackEffectSpec {
		id: DUCKING_TYPE_ID,
		name: "track_audio.effect.ducking",
		params: &[
			TrackParamSpec {
				input: "threshold_db",
				label: "audio.props.duck_threshold",
				min: -80.0,
				max: 0.0,
				step: 1.0,
				default: -30.0,
			},
			TrackParamSpec {
				input: "amount_db",
				label: "audio.props.duck_amount",
				min: -40.0,
				max: 0.0,
				step: 1.0,
				default: -12.0,
			},
			TrackParamSpec {
				input: "attack_ms",
				label: "audio.props.duck_attack",
				min: 0.1,
				max: 500.0,
				step: 0.1,
				default: 50.0,
			},
			TrackParamSpec {
				input: "release_ms",
				label: "audio.props.duck_release",
				min: 1.0,
				max: 3000.0,
				step: 1.0,
				default: 300.0,
			},
		],
	},
];

/// One selectable sidechain source entry for a track-level Ducking effect.
#[derive(Debug, Clone, PartialEq, Eq)]
pub(crate) struct SidechainOption {
	/// Target audio track id (`None` = Auto / Legacy sequence accumulator).
	pub value: Option<u64>,
	/// User-visible label in the dropdown.
	pub label: String,
	/// `true` when this option represents a stale/deleted or invalid track id
	/// preserved from an existing project.
	pub stale: bool,
}

/// Builds the sidechain dropdown options for a Ducking effect on
/// `active_track_id`.
///
/// Always puts `Auto (Legacy)` (`None`) first, followed by every other audio
/// track in `tracks` (explicitly excluding `active_track_id` to prevent
/// self-sidechain). When `initial_sidechain` names a track id absent from that
/// valid set, a trailing stale indicator option is appended so the existing
/// reference stays visible until the user changes it.
pub(crate) fn build_sidechain_options(
	active_track_id: u64,
	initial_sidechain: Option<u64>,
	tracks: &[AudioTrackInfo],
) -> Vec<SidechainOption> {
	let mut options = Vec::with_capacity(tracks.len() + 1);
	options.push(SidechainOption {
		value: None,
		label: i18n::tr("track_audio.sidechain_auto").to_string(),
		stale: false,
	});
	for track in tracks {
		if track.track_id == active_track_id {
			continue;
		}
		options.push(SidechainOption {
			value: Some(track.track_id),
			label: track.label.clone(),
			stale: false,
		});
	}
	if let Some(stale_id) = initial_sidechain
		&& !options.iter().any(|opt| opt.value == Some(stale_id))
	{
		options.push(SidechainOption {
			value: Some(stale_id),
			label: format!(
				"{} (#{stale_id})",
				i18n::tr("track_audio.sidechain_missing")
			),
			stale: true,
		});
	}
	options
}

struct SidechainField {
	initial: Option<u64>,
	options: Vec<SidechainOption>,
	combo: Entity<ComboBox>,
}

impl SidechainField {
	fn new(
		control: usize,
		active_track_id: u64,
		initial: Option<u64>,
		tracks: &[AudioTrackInfo],
		window: &mut Window,
		cx: &mut Context<TrackAudioEffectsContent>,
	) -> Self {
		let options = build_sidechain_options(active_track_id, initial, tracks);
		let combo_options = options
			.iter()
			.enumerate()
			.map(|(index, opt)| ComboBoxOption::new(index, opt.label.clone()))
			.collect();
		let combo = cx.new(|cx| ComboBox::new(control, combo_options, window, cx));
		let selected = options
			.iter()
			.position(|opt| opt.value == initial)
			.unwrap_or(0);
		combo.update(cx, |combo, cx| combo.set_selected(Some(selected), cx));
		cx.subscribe(&combo, |_this, _combo, _event: &ComboBoxEvent, cx| {
			cx.notify();
		})
		.detach();
		Self {
			initial,
			options,
			combo,
		}
	}

	fn selected_track(&self, cx: &App) -> Option<u64> {
		self.combo
			.read(cx)
			.selected()
			.and_then(|index| self.options.get(index))
			.and_then(|opt| opt.value)
	}

	fn selected_label(&self, cx: &App) -> String {
		self.combo
			.read(cx)
			.selected()
			.and_then(|index| self.options.get(index))
			.map(|opt| opt.label.clone())
			.unwrap_or_else(|| i18n::tr("track_audio.sidechain_auto").to_string())
	}
}

enum TrackEffectSource {
	Existing(usize),
	Added(&'static str),
}

struct TrackParamField {
	input: &'static str,
	label: &'static str,
	initial: f64,
	field: Entity<SpinBox>,
}

struct TrackEffectRow {
	control: usize,
	source: TrackEffectSource,
	title: SharedString,
	known: bool,
	was_enabled: bool,
	enabled: Entity<CheckBox>,
	params: Vec<TrackParamField>,
	sidechain: Option<SidechainField>,
}

impl TrackEffectRow {
	#[allow(clippy::too_many_arguments)]
	fn new(
		control: usize,
		active_track_id: u64,
		source: TrackEffectSource,
		spec: Option<&TrackEffectSpec>,
		initial: Option<&TrackAudioEffect>,
		tracks: &[AudioTrackInfo],
		window: &mut Window,
		cx: &mut Context<TrackAudioEffectsContent>,
	) -> Self {
		let was_enabled = initial.is_none_or(|effect| effect.enabled);
		let title: SharedString = match spec {
			Some(spec) => i18n::tr(spec.name).into(),
			None => initial
				.map_or_else(String::new, |effect| effect.type_id.clone())
				.into(),
		};
		let enabled = cx.new(|cx| {
			let state = if was_enabled {
				CheckState::Checked
			} else {
				CheckState::Unchecked
			};
			CheckBox::new(control, state, window, cx).with_label(title.clone())
		});
		subscribe_checkbox(&enabled, cx);
		let params = spec
			.into_iter()
			.flat_map(|spec| spec.params)
			.enumerate()
			.map(|(offset, param)| {
				let value = initial
					.and_then(|effect| effect.params.iter().find(|(id, _)| id == param.input))
					.map(|(_, value)| *value)
					.filter(|value| value.is_finite())
					.unwrap_or(param.default);
				let eff_min = param.min.min(value);
				let eff_max = param.max.max(value);
				let field = cx.new(|cx| {
					SpinBox::new(
						control + offset + 1,
						SliderModel::new(ValueKind::Float, eff_min, eff_max, param.step, value),
						window,
						cx,
					)
				});
				let committed = field.read(cx).value_on_commit(cx).to_f64();
				TrackParamField {
					input: param.input,
					label: param.label,
					initial: committed,
					field,
				}
			})
			.collect();
		let is_ducking = spec.is_some_and(|spec| spec.id == DUCKING_TYPE_ID);
		let sidechain = is_ducking.then(|| {
			let initial_sc = initial
				.and_then(|effect| effect.sidechain_track)
				.map(|id| id.raw())
				.filter(|&raw| raw != 0);
			SidechainField::new(
				control + CONTROL_ROW_STRIDE - 1,
				active_track_id,
				initial_sc,
				tracks,
				window,
				cx,
			)
		});
		Self {
			control,
			source,
			title,
			known: spec.is_some(),
			was_enabled,
			enabled,
			params,
			sidechain,
		}
	}
}

struct TrackDraft {
	info: AudioTrackInfo,
	rows: Vec<TrackEffectRow>,
	removed: Vec<usize>,
}

impl TrackDraft {
	fn edits(&self, cx: &App) -> Vec<TrackAudioEdit> {
		if self.info.locked {
			return Vec::new();
		}
		let mut removed = self.removed.clone();
		removed.sort_unstable_by(|a, b| b.cmp(a));
		let mut edits: Vec<TrackAudioEdit> =
			removed.into_iter().map(TrackAudioEdit::Remove).collect();
		for (index, row) in self.rows.iter().enumerate() {
			if let TrackEffectSource::Added(type_id) = row.source {
				edits.push(TrackAudioEdit::Add(type_id));
			}
			let enabled = row.enabled.read(cx).state() == CheckState::Checked;
			if enabled != row.was_enabled {
				edits.push(TrackAudioEdit::SetEnabled(index, enabled));
			}
			for param in &row.params {
				let value = param.field.read(cx).value_on_commit(cx).to_f64();
				if value != param.initial {
					edits.push(TrackAudioEdit::SetParam(index, param.input, value));
				}
			}
			if let Some(sidechain) = &row.sidechain {
				let selected = sidechain.selected_track(cx);
				if selected != sidechain.initial {
					edits.push(TrackAudioEdit::SetSidechainTrack(index, selected));
				}
			}
		}
		edits
	}
}

/// Dialog content for editing track-level audio effect chains across all audio
/// tracks in the current sequence.
pub struct TrackAudioEffectsContent {
	tracks: Vec<AudioTrackInfo>,
	drafts: Vec<TrackDraft>,
	active_track: usize,
	track_selector: Entity<ComboBox>,
	add_effect_picker: Entity<ComboBox>,
	next_control: usize,
	error: Option<String>,
}

impl TrackAudioEffectsContent {
	/// Builds the Track Audio Effects editor seeded with every audio track and
	/// its current effect chain.
	///
	/// `initial_track_id` pre-selects that track when present in `tracks`,
	/// otherwise the first track is selected. All edits stay staged per track
	/// in memory until the caller reads [`Self::commits`] on OK.
	pub fn new(
		tracks: Vec<AudioTrackInfo>,
		initial_track_id: Option<u64>,
		chains: &[(u64, Vec<TrackAudioEffect>)],
		window: &mut Window,
		cx: &mut Context<Self>,
	) -> Self {
		let active_track = initial_track_id
			.and_then(|id| tracks.iter().position(|t| t.track_id == id))
			.unwrap_or(0);

		let track_options: Vec<ComboBoxOption> = tracks
			.iter()
			.enumerate()
			.map(|(index, track)| {
				let label = if track.locked {
					format!("{} ({})", track.label, i18n::tr("track_audio.locked_badge"))
				} else {
					track.label.clone()
				};
				ComboBoxOption::new(index, label)
			})
			.collect();
		let track_selector =
			cx.new(|cx| ComboBox::new(CONTROL_TRACK_SELECTOR, track_options, window, cx));
		if !tracks.is_empty() {
			track_selector.update(cx, |combo, cx| combo.set_selected(Some(active_track), cx));
		}
		cx.subscribe(
			&track_selector,
			|this, _combo, event: &ComboBoxEvent, cx| {
				let ComboBoxEvent::Selected { value } = *event;
				if value < this.drafts.len() {
					this.active_track = value;
					this.error = None;
					cx.notify();
				}
			},
		)
		.detach();

		let effect_options: Vec<ComboBoxOption> = TRACK_EFFECTS
			.iter()
			.enumerate()
			.map(|(index, spec)| ComboBoxOption::new(index, i18n::tr(spec.name)))
			.collect();
		let add_effect_picker =
			cx.new(|cx| ComboBox::new(CONTROL_ADD_PICKER, effect_options, window, cx));
		add_effect_picker.update(cx, |combo, cx| combo.set_selected(Some(0), cx));
		cx.subscribe(&add_effect_picker, |_this, _, _: &ComboBoxEvent, cx| {
			cx.notify();
		})
		.detach();

		let mut next_control = CONTROL_ROW_START;
		let drafts = tracks
			.iter()
			.map(|info| {
				let chain = chains
					.iter()
					.find(|(id, _)| *id == info.track_id)
					.map(|(_, effects)| effects.as_slice())
					.unwrap_or(&[]);
				let rows = chain
					.iter()
					.enumerate()
					.map(|(index, effect)| {
						let spec = TRACK_EFFECTS.iter().find(|spec| spec.id == effect.type_id);
						let control = next_control;
						next_control += CONTROL_ROW_STRIDE;
						TrackEffectRow::new(
							control,
							info.track_id,
							TrackEffectSource::Existing(index),
							spec,
							Some(effect),
							&tracks,
							window,
							cx,
						)
					})
					.collect();
				TrackDraft {
					info: info.clone(),
					rows,
					removed: Vec::new(),
				}
			})
			.collect();

		Self {
			tracks,
			drafts,
			active_track,
			track_selector,
			add_effect_picker,
			next_control,
			error: None,
		}
	}

	/// The currently selected audio track id, if any.
	pub fn active_track_id(&self) -> Option<u64> {
		self.drafts.get(self.active_track).map(|d| d.info.track_id)
	}

	/// Switches the active track by index (preserving staged edits on every
	/// track).
	pub fn select_track_index(&mut self, index: usize, cx: &mut Context<Self>) {
		if index >= self.drafts.len() {
			return;
		}
		self.active_track = index;
		self.error = None;
		self.track_selector
			.update(cx, |combo, cx| combo.set_selected(Some(index), cx));
		cx.notify();
	}

	/// Appends the currently chosen effect from the Add picker to the active
	/// track's chain (no-op when the active track is locked).
	pub fn add_selected_effect(&mut self, window: &mut Window, cx: &mut Context<Self>) {
		let spec_index = self.add_effect_picker.read(cx).selected().unwrap_or(0);
		if let Some(spec) = TRACK_EFFECTS.get(spec_index) {
			self.add_effect_spec(spec, window, cx);
		}
	}

	/// Appends a built-in effect by `type_id` to the active track's chain
	/// (no-op when unknown or when the active track is locked).
	pub fn add_effect(&mut self, type_id: &str, window: &mut Window, cx: &mut Context<Self>) {
		if let Some(spec) = TRACK_EFFECTS.iter().find(|spec| spec.id == type_id) {
			self.add_effect_spec(spec, window, cx);
		}
	}

	fn add_effect_spec(
		&mut self,
		spec: &'static TrackEffectSpec,
		window: &mut Window,
		cx: &mut Context<Self>,
	) {
		let Some(draft) = self.drafts.get(self.active_track) else {
			return;
		};
		if draft.info.locked {
			return;
		}
		let track_id = draft.info.track_id;
		let control = self.next_control;
		self.next_control += CONTROL_ROW_STRIDE;
		let row = TrackEffectRow::new(
			control,
			track_id,
			TrackEffectSource::Added(spec.id),
			Some(spec),
			None,
			&self.tracks,
			window,
			cx,
		);
		if let Some(draft) = self.drafts.get_mut(self.active_track) {
			draft.rows.push(row);
			self.error = None;
			cx.notify();
		}
	}

	/// Removes the effect at `row_index` from the active track's staged chain
	/// (no-op when the active track is locked or out of range).
	pub fn remove_effect(&mut self, row_index: usize, cx: &mut Context<Self>) {
		let Some(draft) = self.drafts.get_mut(self.active_track) else {
			return;
		};
		if draft.info.locked || row_index >= draft.rows.len() {
			return;
		}
		if let TrackEffectSource::Existing(original) = draft.rows.remove(row_index).source {
			draft.removed.push(original);
		}
		self.error = None;
		cx.notify();
	}

	/// Collects all non-empty per-track edit lists across every track in the
	/// dialog.
	pub fn commits(&self, cx: &App) -> Vec<(u64, Vec<TrackAudioEdit>)> {
		self.drafts
			.iter()
			.filter_map(|draft| {
				let edits = draft.edits(cx);
				(!edits.is_empty()).then_some((draft.info.track_id, edits))
			})
			.collect()
	}

	/// Sets or clears the validation/commit error banner shown at the bottom of
	/// the dialog.
	pub fn set_error(&mut self, error: Option<String>, cx: &mut Context<Self>) {
		self.error = error;
		cx.notify();
	}

	/// Returns the currently displayed error banner text, if any.
	pub fn error(&self) -> Option<&str> {
		self.error.as_deref()
	}

	#[cfg(test)]
	pub(crate) fn active_row_count(&self) -> usize {
		self.drafts
			.get(self.active_track)
			.map_or(0, |d| d.rows.len())
	}

	#[cfg(test)]
	pub(crate) fn active_sidechain_options(&self, row_index: usize) -> Option<&[SidechainOption]> {
		self.drafts
			.get(self.active_track)?
			.rows
			.get(row_index)?
			.sidechain
			.as_ref()
			.map(|sc| sc.options.as_slice())
	}

	#[cfg(test)]
	pub(crate) fn select_sidechain_option(
		&mut self,
		row_index: usize,
		option_index: usize,
		cx: &mut Context<Self>,
	) {
		let Some(draft) = self.drafts.get(self.active_track) else {
			return;
		};
		if draft.info.locked {
			return;
		}
		let Some(sc) = draft.rows.get(row_index).and_then(|r| r.sidechain.as_ref()) else {
			return;
		};
		if option_index >= sc.options.len() {
			return;
		}
		let combo = sc.combo.clone();
		combo.update(cx, |combo, cx| combo.set_selected(Some(option_index), cx));
		cx.notify();
	}
}

impl Render for TrackAudioEffectsContent {
	fn render(&mut self, window: &mut Window, cx: &mut Context<Self>) -> impl IntoElement {
		let colors = cx.default_colors().clone();
		let Some(draft) = self.drafts.get(self.active_track) else {
			return div()
				.text_sm()
				.text_color(colors.disabled)
				.child(i18n::tr("track_audio.no_audio_tracks"));
		};
		let locked = draft.info.locked;

		let track_bar = form_row(
			&colors,
			i18n::tr("track_audio.track").into(),
			div()
				.flex()
				.items_center()
				.gap_2()
				.child(
					div()
						.flex_1()
						.debug_selector(|| "track-audio-track-selector".into())
						.child(self.track_selector.clone()),
				)
				.when(locked, |el| {
					el.child(
						div()
							.debug_selector(|| "track-audio-locked-badge".into())
							.px_2()
							.py_1()
							.rounded_md()
							.border_1()
							.border_color(gpui_kit::rgb(0xd97706))
							.text_xs()
							.text_color(gpui_kit::rgb(0xf59e0b))
							.child(i18n::tr("track_audio.locked_badge")),
					)
				}),
		);

		let locked_notice = locked.then(|| {
			div()
				.debug_selector(|| "track-audio-locked-notice".into())
				.p_2()
				.rounded_md()
				.border_1()
				.border_color(gpui_kit::rgb(0xd97706))
				.text_xs()
				.text_color(gpui_kit::rgb(0xf59e0b))
				.child(i18n::tr("track_audio.locked_notice"))
		});

		let add_button = if locked {
			pill_button(
				"track-audio-add-disabled",
				i18n::tr("track_audio.add_button"),
				colors.background,
				colors.background,
				colors.disabled,
			)
			.debug_selector(|| "track-audio-add-button".into())
		} else {
			let on_add = cx.listener(|this, _, window, cx| {
				this.add_selected_effect(window, cx);
			});
			pill_button(
				"track-audio-add",
				i18n::tr("track_audio.add_button"),
				colors.background,
				crate::widgets::theme::neutral_hover(&colors),
				colors.text,
			)
			.debug_selector(|| "track-audio-add-button".into())
			.on_click(on_add)
		};

		let add_bar = form_row(
			&colors,
			i18n::tr("track_audio.add_effect").into(),
			div()
				.flex()
				.items_center()
				.gap_2()
				.child(if locked {
					let selected_label = self
						.add_effect_picker
						.read(cx)
						.selected()
						.and_then(|i| TRACK_EFFECTS.get(i))
						.map(|spec| i18n::tr(spec.name))
						.unwrap_or("");
					div()
						.flex_1()
						.px_2()
						.py_1()
						.rounded_md()
						.border_1()
						.border_color(colors.border)
						.text_sm()
						.text_color(colors.disabled)
						.child(selected_label)
				} else {
					div()
						.flex_1()
						.debug_selector(|| "track-audio-add-picker".into())
						.child(self.add_effect_picker.clone())
				})
				.child(add_button),
		);

		let cards: Vec<_> = draft
			.rows
			.iter()
			.enumerate()
			.map(|(index, row)| {
				let header = if locked {
					let state_label = if row.enabled.read(cx).state() == CheckState::Checked {
						i18n::tr("track_audio.enabled")
					} else {
						i18n::tr("track_audio.bypassed")
					};
					div()
						.flex()
						.items_center()
						.justify_between()
						.gap_2()
						.child(
							div()
								.text_sm()
								.text_color(colors.disabled)
								.child(format!("{} ({state_label})", row.title)),
						)
						.child(
							pill_button(
								"track-audio-remove-disabled",
								i18n::tr("inspector.context.remove"),
								colors.background,
								colors.background,
								colors.disabled,
							)
							.debug_selector(move || format!("track-audio-effect-remove-{index}")),
						)
				} else {
					let on_remove = cx.listener(move |this, _, _, cx| {
						this.remove_effect(index, cx);
					});
					div()
						.flex()
						.items_center()
						.justify_between()
						.gap_2()
						.child(
							div()
								.debug_selector(move || {
									format!("track-audio-effect-enable-{index}")
								})
								.child(row.enabled.clone()),
						)
						.child(
							pill_button(
								"track-audio-remove",
								i18n::tr("inspector.context.remove"),
								colors.background,
								crate::widgets::theme::neutral_hover(&colors),
								colors.text,
							)
							.debug_selector(move || format!("track-audio-effect-remove-{index}"))
							.on_click(on_remove),
						)
				};

				let mut card = div()
					.id(ElementId::named_usize("track-audio-effect", row.control))
					.flex()
					.flex_col()
					.gap_2()
					.p_2()
					.rounded_md()
					.border_1()
					.border_color(colors.border)
					.child(header);

				if !row.known {
					card = card.child(
						div()
							.text_xs()
							.text_color(colors.disabled)
							.child(i18n::tr("track_audio.unknown_effect")),
					);
				}

				if let Some(sidechain) = &row.sidechain {
					let sidechain_control = if locked {
						div()
							.px_2()
							.py_1()
							.rounded_md()
							.border_1()
							.border_color(colors.border)
							.text_sm()
							.text_color(colors.disabled)
							.child(sidechain.selected_label(cx))
					} else {
						div()
							.debug_selector(move || format!("track-audio-effect-sidechain-{index}"))
							.child(sidechain.combo.clone())
					};
					card = card.child(form_row(
						&colors,
						i18n::tr("track_audio.sidechain_source").into(),
						sidechain_control,
					));
				}

				for param in &row.params {
					let input = param.input;
					let param_control = if locked {
						let value = param.field.read(cx).value_on_commit(cx).to_f64();
						div()
							.px_2()
							.py_1()
							.rounded_md()
							.border_1()
							.border_color(colors.border)
							.text_sm()
							.text_color(colors.disabled)
							.child(format!("{value:.2}"))
					} else {
						div()
							.debug_selector(move || {
								format!("track-audio-effect-param-{index}-{input}")
							})
							.child(param.field.clone())
					};
					card = card.child(form_row(
						&colors,
						i18n::tr(param.label).into(),
						param_control,
					));
				}

				card
			})
			.collect();

		let mut fields = div()
			.flex()
			.flex_col()
			.gap_3()
			.w_full()
			.child(track_bar)
			.children(locked_notice)
			.child(add_bar)
			.child(div().h_px().border_t_1().border_color(colors.border));

		if cards.is_empty() {
			fields = fields.child(
				div()
					.py_2()
					.text_xs()
					.text_color(colors.disabled)
					.child(i18n::tr("track_audio.empty_chain")),
			);
		} else {
			fields = fields.children(cards);
		}

		div()
			.flex()
			.flex_col()
			.gap_2()
			.child(
				div()
					.id("track-audio-effects-scroll")
					.overflow_y_scroll()
					.max_h(window.viewport_size().height * 0.65)
					.pr_2()
					.child(fields),
			)
			.child(if let Some(error) = &self.error {
				div()
					.debug_selector(|| "track-audio-error".into())
					.text_color(gpui_kit::rgb(0xe5484d))
					.text_xs()
					.child(error.clone())
			} else {
				div()
			})
	}
}

#[cfg(test)]
mod tests {
	use super::*;
	use gpui_kit::{TestAppContext, VisualTestContext, size};
	use quercus_engine_rs::node::NodeId;

	fn sample_tracks() -> Vec<AudioTrackInfo> {
		vec![
			AudioTrackInfo {
				track_id: 101,
				display_index: 2,
				label: "A1".into(),
				locked: false,
			},
			AudioTrackInfo {
				track_id: 102,
				display_index: 3,
				label: "A2".into(),
				locked: false,
			},
			AudioTrackInfo {
				track_id: 103,
				display_index: 4,
				label: "A3".into(),
				locked: true,
			},
		]
	}

	#[test]
	fn sidechain_options_exclude_self_and_handle_stale_track() {
		let tracks = sample_tracks();
		let valid = build_sidechain_options(102, None, &tracks);
		assert_eq!(valid.len(), 3);
		assert_eq!(valid[0].value, None);
		assert!(!valid[0].stale);
		assert_eq!(valid[1].value, Some(101));
		assert_eq!(valid[2].value, Some(103));
		assert!(
			!valid.iter().any(|opt| opt.value == Some(102)),
			"active track must never appear as its own sidechain source"
		);

		// Existing stale/deleted sidechain track id is shown as a trailing stale option.
		let stale = build_sidechain_options(102, Some(999), &tracks);
		assert_eq!(stale.len(), 4);
		assert_eq!(stale[3].value, Some(999));
		assert!(stale[3].stale);
		assert!(stale[3].label.contains("999"));
	}

	#[gpui_kit::test]
	async fn multi_track_drafts_preserve_edits_and_build_atomic_commits(cx: &mut TestAppContext) {
		cx.update(|cx| {
			gpui_kit::init(cx);
			cx.init_colors();
		});
		let tracks = sample_tracks();
		let chains = vec![
			(
				101,
				vec![
					TrackAudioEffect {
						type_id: "org.olivevideoeditor.Olive.volume".into(),
						enabled: true,
						params: vec![("volume_in".into(), 6.0)],
						sidechain_track: None,
					},
					TrackAudioEffect {
						type_id: "org.example.unknown_plugin".into(),
						enabled: true,
						params: vec![("mystery".into(), 42.0)],
						sidechain_track: None,
					},
				],
			),
			(
				102,
				vec![TrackAudioEffect {
					type_id: DUCKING_TYPE_ID.into(),
					enabled: true,
					params: vec![("threshold_db".into(), -25.0), ("amount_db".into(), -10.0)],
					sidechain_track: Some(NodeId::from_raw(999)),
				}],
			),
			(
				103,
				vec![TrackAudioEffect {
					type_id: "org.olivevideoeditor.Olive.limiter".into(),
					enabled: true,
					params: vec![("ceiling_db".into(), -2.0)],
					sidechain_track: None,
				}],
			),
		];
		let window = cx.open_window(size(px(640.0), px(1200.0)), |window, cx| {
			TrackAudioEffectsContent::new(tracks, Some(102), &chains, window, cx)
		});
		let content = window.root(cx).unwrap();
		let mut visual = VisualTestContext::from_window(window.into(), cx);

		// Starts on track 102 with untouched chains -> empty commits (even with
		// out-of-range volume 6.0, unknown effect, and stale sidechain 999).
		assert_eq!(
			visual.read(|cx| content.read(cx).active_track_id()),
			Some(102)
		);
		assert!(visual.read(|cx| content.read(cx).commits(cx)).is_empty());

		// Inspect stale sidechain options on track 102's Ducking effect.
		let sc_opts = visual.read(|cx| {
			content
				.read(cx)
				.active_sidechain_options(0)
				.unwrap()
				.to_vec()
		});
		assert_eq!(sc_opts.len(), 4);
		assert!(sc_opts[3].stale);
		assert_eq!(sc_opts[3].value, Some(999));

		// Switch Ducking sidechain from stale 999 to A1 (option index 1).
		visual.update(|_window, cx| {
			content.update(cx, |this, cx| this.select_sidechain_option(0, 1, cx));
		});
		// Add EQ on track 102 and edit low_gain_db.
		visual.update(|window, cx| {
			content.update(cx, |this, cx| {
				this.add_effect("org.olivevideoeditor.Olive.eq", window, cx);
			});
		});
		visual.update(|window, cx| window.draw(cx).clear(cx));
		let eq_low = visual
			.debug_bounds("track-audio-effect-param-1-low_gain_db")
			.expect("EQ low_gain_db spinbox");
		visual.simulate_click(eq_low.center(), gpui_kit::Modifiers::none());
		visual.simulate_keystrokes("6");

		// Switch to track 101: remove Volume (index 0), bypass unknown effect (now index 0),
		// and add a new Ducking effect routed to A2 (track 102 -> option index 1).
		visual.update(|_window, cx| {
			content.update(cx, |this, cx| this.select_track_index(0, cx));
		});
		assert_eq!(
			visual.read(|cx| content.read(cx).active_track_id()),
			Some(101)
		);
		visual.update(|window, cx| {
			content.update(cx, |this, cx| {
				this.remove_effect(0, cx);
				this.add_effect(DUCKING_TYPE_ID, window, cx);
				this.select_sidechain_option(1, 1, cx);
			});
		});
		visual.update(|window, cx| window.draw(cx).clear(cx));
		let unknown_enable = visual
			.debug_bounds("track-audio-effect-enable-0")
			.expect("unknown effect checkbox");
		let mut point = unknown_enable.center();
		point.x = unknown_enable.origin.x + px(8.0);
		visual.simulate_click(point, gpui_kit::Modifiers::none());

		// Switch to locked track 103: mutations must be ignored and locked notice rendered.
		visual.update(|_window, cx| {
			content.update(cx, |this, cx| this.select_track_index(2, cx));
		});
		assert_eq!(
			visual.read(|cx| content.read(cx).active_track_id()),
			Some(103)
		);
		visual.update(|window, cx| {
			window.draw(cx).clear(cx);
			content.update(cx, |this, cx| {
				this.add_effect("org.olivevideoeditor.Olive.pan", window, cx);
				this.remove_effect(0, cx);
			});
		});
		assert!(
			visual.debug_bounds("track-audio-locked-notice").is_some(),
			"locked track displays locked notice"
		);
		assert_eq!(visual.read(|cx| content.read(cx).active_row_count()), 1);

		// Commits contain staged edits for BOTH track 101 and track 102, and none for locked 103.
		let commits = visual.read(|cx| content.read(cx).commits(cx));
		assert_eq!(
			commits,
			vec![
				(
					101,
					vec![
						TrackAudioEdit::Remove(0),
						TrackAudioEdit::SetEnabled(0, false),
						TrackAudioEdit::Add(DUCKING_TYPE_ID),
						TrackAudioEdit::SetSidechainTrack(1, Some(102)),
					]
				),
				(
					102,
					vec![
						TrackAudioEdit::SetSidechainTrack(0, Some(101)),
						TrackAudioEdit::Add("org.olivevideoeditor.Olive.eq"),
						TrackAudioEdit::SetParam(1, "low_gain_db", 6.0),
					]
				),
			]
		);

		// Switching back to 102 and clearing sidechain back to Auto (Legacy) emits None.
		visual.update(|_window, cx| {
			content.update(cx, |this, cx| {
				this.select_track_index(1, cx);
				this.select_sidechain_option(0, 0, cx);
			});
		});
		let commits_auto = visual.read(|cx| content.read(cx).commits(cx));
		assert_eq!(
			commits_auto[1],
			(
				102,
				vec![
					TrackAudioEdit::SetSidechainTrack(0, None),
					TrackAudioEdit::Add("org.olivevideoeditor.Olive.eq"),
					TrackAudioEdit::SetParam(1, "low_gain_db", 6.0),
				]
			)
		);
	}
}
