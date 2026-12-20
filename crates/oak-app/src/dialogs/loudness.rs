// Oak Video Editor - Non-Linear Video Editor
// Copyright (C) 2026 Oak Team
//
// This program is free software: you can redistribute it and/or modify
// it under the terms of the GNU General Public License as published by
// the Free Software Foundation, either version 3 of the License, or
// (at your option) any later version.
//
// This program is distributed in the hope that it will be useful,
// but WITHOUT ANY WARRANTY; without even the implied warranty of
// MERCHANTABILITY or FITNESS FOR A PARTICULAR PURPOSE.  See the
// GNU General Public License for more details.
//
// You should have received a copy of the GNU General Public License
// along with this program.  If not, see <http://www.gnu.org/licenses/>.

//! Loudness normalization modal content: target LUFS, optional true-peak
//! ceiling, broadcast/streaming presets, scope selection (master bus vs
//! selected clip), and on-demand loudness measurement readout.

use super::*;
use quercus_engine_rs::editor::LoudnessMeasurement;

const SCOPE_CONTROL: usize = 190;
const PRESET_CONTROL: usize = 191;
const TARGET_LUFS_CONTROL: usize = 192;
const TRUE_PEAK_CHECK_CONTROL: usize = 193;
const MAX_TRUE_PEAK_CONTROL: usize = 194;

const TARGET_LUFS_MIN: f64 = -36.0;
const TARGET_LUFS_MAX: f64 = -6.0;
const TARGET_LUFS_STEP: f64 = 0.5;

const MAX_TRUE_PEAK_MIN: f64 = -6.0;
const MAX_TRUE_PEAK_MAX: f64 = 0.0;
const MAX_TRUE_PEAK_STEP: f64 = 0.1;

/// Which audio target the loudness normalization dialog applies to.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum LoudnessScope {
	/// Normalize the active sequence's master bus.
	Sequence,
	/// Normalize the selected timeline clip's audio gain.
	SelectedClip,
}

/// Standard loudness normalization presets plus manual customization.
#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum LoudnessPreset {
	/// Streaming / YouTube (`-14.0 LUFS`, `-1.0 dBFS` True Peak).
	Streaming,
	/// Podcast / Web (`-16.0 LUFS`, `-1.0 dBFS` True Peak).
	Podcast,
	/// Broadcast EBU R128 (`-23.0 LUFS`, `-1.0 dBFS` True Peak).
	BroadcastEbu,
	/// Broadcast ATSC A/85 (`-24.0 LUFS`, `-2.0 dBFS` True Peak).
	BroadcastAtsc,
	/// Manual target LUFS / true-peak configuration.
	Custom,
}

impl LoudnessPreset {
	const ALL: [Self; 5] = [
		Self::Streaming,
		Self::Podcast,
		Self::BroadcastEbu,
		Self::BroadcastAtsc,
		Self::Custom,
	];

	/// Maps a combo-box option index to its preset variant.
	pub const fn from_index(index: usize) -> Self {
		match index {
			0 => Self::Streaming,
			1 => Self::Podcast,
			2 => Self::BroadcastEbu,
			3 => Self::BroadcastAtsc,
			_ => Self::Custom,
		}
	}

	/// Stable combo-box option index for this preset.
	pub const fn index(self) -> usize {
		match self {
			Self::Streaming => 0,
			Self::Podcast => 1,
			Self::BroadcastEbu => 2,
			Self::BroadcastAtsc => 3,
			Self::Custom => 4,
		}
	}

	/// Standard `(target_lufs, max_true_peak_dbfs)` pair, or `None` for
	/// [`Self::Custom`].
	pub const fn targets(self) -> Option<(f64, f64)> {
		match self {
			Self::Streaming => Some((-14.0, -1.0)),
			Self::Podcast => Some((-16.0, -1.0)),
			Self::BroadcastEbu => Some((-23.0, -1.0)),
			Self::BroadcastAtsc => Some((-24.0, -2.0)),
			Self::Custom => None,
		}
	}

	const fn i18n_key(self) -> &'static str {
		match self {
			Self::Streaming => "audio.normalize.preset.streaming",
			Self::Podcast => "audio.normalize.preset.podcast",
			Self::BroadcastEbu => "audio.normalize.preset.ebu_r128",
			Self::BroadcastAtsc => "audio.normalize.preset.atsc_a85",
			Self::Custom => "audio.normalize.preset.custom",
		}
	}
}

/// Display state of the on-demand loudness measurement readout.
#[derive(Debug, Clone, Copy, PartialEq)]
pub enum MeasurementDisplay {
	/// No measurement has been requested yet in this dialog session.
	NotMeasured,
	/// Finite integrated LUFS and approximate true peak measurement.
	Measured(LoudnessMeasurement),
	/// Measurement returned `None` or non-finite values (silence / error).
	SilentOrUnavailable,
}

fn target_lufs_model(value: f64) -> SliderModel {
	SliderModel::new(
		ValueKind::Float,
		TARGET_LUFS_MIN,
		TARGET_LUFS_MAX,
		TARGET_LUFS_STEP,
		value,
	)
}

fn max_true_peak_model(value: f64) -> SliderModel {
	SliderModel::new(
		ValueKind::Float,
		MAX_TRUE_PEAK_MIN,
		MAX_TRUE_PEAK_MAX,
		MAX_TRUE_PEAK_STEP,
		value,
	)
}

/// Dedicated dialog content for normalizing sequence or clip audio loudness.
pub struct LoudnessNormalizeContent {
	/// Scope combo box, created only when a selected clip is available.
	scope: Option<Entity<ComboBox>>,
	preset: Entity<ComboBox>,
	target_lufs: Entity<SpinBox>,
	true_peak_enabled: Entity<CheckBox>,
	max_true_peak: Entity<SpinBox>,
	measurement: MeasurementDisplay,
	error: Option<String>,
}

impl LoudnessNormalizeContent {
	/// Creates a loudness normalization dialog seeded with the default
	/// Streaming / YouTube preset (`-14.0 LUFS`, `-1.0 dBFS` true peak limit).
	///
	/// When `has_clip` is `true`, the scope picker exposes both
	/// `Sequence (Master Bus)` (default) and `Selected Clip`. When `has_clip`
	/// is `false`, only `Sequence (Master Bus)` is shown and no clip option is
	/// exposed.
	pub fn new(has_clip: bool, window: &mut Window, cx: &mut Context<Self>) -> Self {
		let scope = has_clip.then(|| {
			let options = vec![
				ComboBoxOption::new(0, i18n::tr("audio.normalize.scope.sequence")),
				ComboBoxOption::new(1, i18n::tr("audio.normalize.scope.clip")),
			];
			let combo = cx.new(|cx| ComboBox::new(SCOPE_CONTROL, options, window, cx));
			combo.update(cx, |combo, cx| combo.set_selected(Some(0), cx));
			cx.subscribe(&combo, |this, _combo, _event: &ComboBoxEvent, cx| {
				this.error = None;
				cx.notify();
			})
			.detach();
			combo
		});

		let preset_options: Vec<ComboBoxOption> = LoudnessPreset::ALL
			.iter()
			.map(|preset| ComboBoxOption::new(preset.index(), i18n::tr(preset.i18n_key())))
			.collect();
		let preset = cx.new(|cx| ComboBox::new(PRESET_CONTROL, preset_options, window, cx));
		preset.update(cx, |combo, cx| {
			combo.set_selected(Some(LoudnessPreset::Streaming.index()), cx);
		});

		let (default_lufs, default_peak) = LoudnessPreset::Streaming
			.targets()
			.expect("streaming preset has target values");
		let target_lufs = cx.new(|cx| {
			SpinBox::new(
				TARGET_LUFS_CONTROL,
				target_lufs_model(default_lufs),
				window,
				cx,
			)
		});
		let true_peak_enabled = cx.new(|cx| {
			CheckBox::new(TRUE_PEAK_CHECK_CONTROL, CheckState::Checked, window, cx)
				.with_label(i18n::tr("audio.normalize.true_peak_limit"))
		});
		let max_true_peak = cx.new(|cx| {
			SpinBox::new(
				MAX_TRUE_PEAK_CONTROL,
				max_true_peak_model(default_peak),
				window,
				cx,
			)
		});

		// Picking a built-in preset updates target LUFS and enables the
		// preset's true-peak ceiling. Programmatic setters emit no events, so
		// the subscriptions cannot loop.
		cx.subscribe(&preset, |this, _combo, event: &ComboBoxEvent, cx| {
			let ComboBoxEvent::Selected { value } = event;
			this.apply_preset_values(LoudnessPreset::from_index(*value), cx);
		})
		.detach();

		// Manually changing target LUFS, true-peak ceiling, or the protection
		// toggle switches the preset dropdown to Custom.
		cx.subscribe(&target_lufs, |this, _spin, event: &SpinBoxEvent, cx| {
			if matches!(
				event,
				SpinBoxEvent::ValueChanged { .. } | SpinBoxEvent::EditCommitted { .. }
			) {
				this.switch_to_custom(cx);
			}
		})
		.detach();

		cx.subscribe(&max_true_peak, |this, _spin, event: &SpinBoxEvent, cx| {
			if matches!(
				event,
				SpinBoxEvent::ValueChanged { .. } | SpinBoxEvent::EditCommitted { .. }
			) {
				this.switch_to_custom(cx);
			}
		})
		.detach();

		cx.subscribe(
			&true_peak_enabled,
			|this, check, event: &CheckBoxEvent, cx| {
				let CheckBoxEvent::Toggled { state, .. } = event;
				check.update(cx, |check, cx| check.set_state(*state, cx));
				this.switch_to_custom(cx);
			},
		)
		.detach();

		Self {
			scope,
			preset,
			target_lufs,
			true_peak_enabled,
			max_true_peak,
			measurement: MeasurementDisplay::NotMeasured,
			error: None,
		}
	}

	fn apply_preset_values(&mut self, preset: LoudnessPreset, cx: &mut Context<Self>) {
		if let Some((lufs, peak)) = preset.targets() {
			self.target_lufs
				.update(cx, |spin, cx| spin.set_model(target_lufs_model(lufs), cx));
			self.true_peak_enabled
				.update(cx, |check, cx| check.set_state(CheckState::Checked, cx));
			self.max_true_peak
				.update(cx, |spin, cx| spin.set_model(max_true_peak_model(peak), cx));
		}
		self.error = None;
		cx.notify();
	}

	fn switch_to_custom(&mut self, cx: &mut Context<Self>) {
		self.preset.update(cx, |combo, cx| {
			combo.set_selected(Some(LoudnessPreset::Custom.index()), cx);
		});
		self.error = None;
		cx.notify();
	}

	/// Scopes offered by this dialog instance.
	pub fn available_scopes(&self) -> &'static [LoudnessScope] {
		if self.scope.is_some() {
			&[LoudnessScope::Sequence, LoudnessScope::SelectedClip]
		} else {
			&[LoudnessScope::Sequence]
		}
	}

	/// Currently selected normalization scope.
	pub fn scope(&self, cx: &App) -> LoudnessScope {
		match self
			.scope
			.as_ref()
			.and_then(|combo| combo.read(cx).selected())
		{
			Some(1) => LoudnessScope::SelectedClip,
			_ => LoudnessScope::Sequence,
		}
	}

	/// Programmatically selects a normalization scope if available.
	/// Returns `false` when `SelectedClip` is requested with no clip available.
	pub fn select_scope(&mut self, scope: LoudnessScope, cx: &mut Context<Self>) -> bool {
		let Some(combo) = &self.scope else {
			return scope == LoudnessScope::Sequence;
		};
		let index = match scope {
			LoudnessScope::Sequence => 0,
			LoudnessScope::SelectedClip => 1,
		};
		combo.update(cx, |combo, cx| combo.set_selected(Some(index), cx));
		self.error = None;
		cx.notify();
		true
	}

	/// Currently selected loudness preset.
	pub fn preset(&self, cx: &App) -> LoudnessPreset {
		let index = self.preset.read(cx).selected().unwrap_or(0);
		LoudnessPreset::from_index(index)
	}

	/// Selects a loudness preset and synchronizes the numeric controls when it
	/// is a built-in preset.
	pub fn select_preset(&mut self, preset: LoudnessPreset, cx: &mut Context<Self>) {
		self.preset
			.update(cx, |combo, cx| combo.set_selected(Some(preset.index()), cx));
		self.apply_preset_values(preset, cx);
	}

	/// Current target integrated loudness in LUFS.
	pub fn target_lufs(&self, cx: &App) -> f64 {
		self.target_lufs.read(cx).value_on_commit(cx).to_f64()
	}

	/// Whether true-peak limiting is enabled.
	pub fn true_peak_enabled(&self, cx: &App) -> bool {
		self.true_peak_enabled.read(cx).state() == CheckState::Checked
	}

	/// Optional true-peak ceiling in dBFS (`None` when true-peak limiting is
	/// unchecked).
	pub fn max_true_peak_dbfs(&self, cx: &App) -> Option<f64> {
		if self.true_peak_enabled(cx) {
			Some(self.max_true_peak.read(cx).value_on_commit(cx).to_f64())
		} else {
			None
		}
	}

	/// Current loudness measurement readout state.
	pub fn measurement(&self) -> MeasurementDisplay {
		self.measurement
	}

	/// Updates the loudness measurement readout from an engine measurement.
	pub fn set_measurement(
		&mut self,
		measurement: Option<LoudnessMeasurement>,
		cx: &mut Context<Self>,
	) {
		self.measurement = match measurement {
			Some(m) if m.integrated_lufs.is_finite() && m.peak_dbfs.is_finite() => {
				MeasurementDisplay::Measured(m)
			}
			_ => MeasurementDisplay::SilentOrUnavailable,
		};
		self.error = None;
		cx.notify();
	}

	/// Current error message shown in the dialog, if any.
	pub fn error(&self) -> Option<&str> {
		self.error.as_deref()
	}

	/// Sets or clears the error message displayed at the bottom of the dialog.
	pub fn set_error(&mut self, error: Option<String>, cx: &mut Context<Self>) {
		self.error = error;
		cx.notify();
	}
}

impl Render for LoudnessNormalizeContent {
	fn render(&mut self, _window: &mut Window, cx: &mut Context<Self>) -> impl IntoElement {
		let colors = cx.default_colors().clone();
		let peak_enabled = self.true_peak_enabled(cx);

		let scope_control = match &self.scope {
			Some(combo) => div()
				.debug_selector(|| "loudness-scope".into())
				.child(combo.clone()),
			None => div()
				.debug_selector(|| "loudness-scope-readonly".into())
				.text_color(colors.text)
				.child(i18n::tr("audio.normalize.scope.sequence")),
		};

		let peak_field = if peak_enabled {
			div()
				.debug_selector(|| "loudness-max-true-peak".into())
				.child(self.max_true_peak.clone())
		} else {
			div()
				.debug_selector(|| "loudness-max-true-peak".into())
				.opacity(0.45)
				.child(self.max_true_peak.clone())
		};

		let measurement_row = match self.measurement {
			MeasurementDisplay::NotMeasured => div(),
			MeasurementDisplay::Measured(m) => div()
				.debug_selector(|| "loudness-measurement".into())
				.text_xs()
				.text_color(colors.text)
				.child(format!(
					"{}: {:.1} LUFS / {:.1} dBFS",
					i18n::tr("audio.normalize.current_measurement"),
					m.integrated_lufs,
					m.peak_dbfs
				)),
			MeasurementDisplay::SilentOrUnavailable => div()
				.debug_selector(|| "loudness-measurement".into())
				.text_xs()
				.text_color(colors.disabled)
				.child(i18n::tr("audio.normalize.measurement_silent")),
		};

		let error_row = if let Some(error) = &self.error {
			div()
				.debug_selector(|| "loudness-error".into())
				.text_color(gpui_kit::rgb(0xe5484d))
				.text_xs()
				.child(error.clone())
		} else {
			div()
		};

		div()
			.flex()
			.flex_col()
			.gap_3()
			.w_full()
			.child(form_row(
				&colors,
				i18n::tr("audio.normalize.scope").into(),
				scope_control,
			))
			.child(form_row(
				&colors,
				i18n::tr("audio.normalize.preset").into(),
				div()
					.debug_selector(|| "loudness-preset".into())
					.child(self.preset.clone()),
			))
			.child(form_row(
				&colors,
				i18n::tr("audio.normalize.target_lufs").into(),
				div()
					.debug_selector(|| "loudness-target-lufs".into())
					.child(self.target_lufs.clone()),
			))
			.child(
				div()
					.debug_selector(|| "loudness-true-peak-enable".into())
					.child(self.true_peak_enabled.clone()),
			)
			.child(form_row(
				&colors,
				i18n::tr("audio.normalize.max_true_peak").into(),
				peak_field,
			))
			.child(measurement_row)
			.child(error_row)
	}
}
