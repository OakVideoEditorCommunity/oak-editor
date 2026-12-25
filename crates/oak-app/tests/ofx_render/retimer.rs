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

use super::*;
use oakapp::oakui::effectchain;
use oakapp::oakui::renderops;
use quercus_engine_rs::node::{NodeKind, Project, redo, undo};
use quercus_engine_rs::{
	editor::KeyframeInterpolation,
	node::{NodeId, NodeValue},
	state::Config,
	types::PixelFormat,
};
const RETIMER: &str = "ofx:retimer:org.oak.test-plugin.retime";
fn samples(f: i64) -> [f32; 3] {
	let v = match f {
		0..=3 => 8.5,
		4 => 7.25,
		5 => 6.,
		6 => 4.75,
		_ => 3.5_f32,
	};
	[v.floor(), v, v.ceil()]
}
pub(super) fn check(editor: &EditorSession, seq: NodeId, host: NodeId, worker: bool) {
	let p = editor.project();
	let entries = effectchain::addable_effects();
	assert!(
		entries
			.iter()
			.any(|e| e.type_id == RETIMER && e.group.as_deref() == Some("Retimer"))
	);
	assert!(
		entries
			.iter()
			.any(|e| e.type_id == format!("{ID}.retime") && e.group.as_deref() == Some("General"))
	);
	for (index, id) in [format!("{ID}.code"), RETIMER.into()]
		.into_iter()
		.enumerate()
	{
		editor
			.execute(EditCommand::EffectInsert {
				host,
				index,
				type_id: id,
			})
			.unwrap();
	}
	let find = |clip| {
		p.effect_chain(clip)
			.into_iter()
			.find(|&n| p.node_type_id(n).as_deref() == Some(RETIMER))
			.unwrap()
	};
	let node = find(host);
	let source = |node| {
		effectchain::params_from_sdk(&editor.parameters(node).unwrap(), RETIMER)
			.into_iter()
			.find(|p| p.input_id == "SourceTime")
			.unwrap()
	};
	let param = source(node);
	assert!(
		param.display_name.contains("SourceTime")
			&& param.display_name != "SourceTime"
			&& param.is_keyframable(),
		"{param:?}"
	);
	let key = |f: i64, v| {
		editor
			.execute(EditCommand::UpsertNodeKeyframe {
				node,
				input_id: "SourceTime".into(),
				element: -1,
				time: Rational::new((f + 3) * 1001, 24000),
				value: NodeValue::float(v),
				interpolation: KeyframeInterpolation::Linear,
				bezier_in: (0., 0.),
				bezier_out: (0., 0.),
			})
			.unwrap()
	};
	key(0, 8.5);
	key(3, 8.5);
	key(7, 3.5);
	assert!(undo());
	assert_eq!(source(node).keyframes.len(), 2);
	assert!(redo());
	assert_eq!(source(node).keyframes.len(), 3);
	editor
		.execute(EditCommand::CopyClips { clips: vec![host] })
		.unwrap();
	let copy = editor
		.execute(EditCommand::PasteClips { playhead_ts: 20 })
		.unwrap()
		.ids[0];
	assert_eq!(source(find(copy)).keyframes.len(), 3);
	assert!(undo());
	let check = |p: &Project, seq, f, expected: [f32; 3]| {
		let renderops::RenderedFrame::Sdk(frame) = renderops::render_sequence_frame(
			p,
			seq,
			f,
			(1001, 24000),
			64,
			36,
			Some(PixelFormat::F32),
		)
		.unwrap();
		let got = &frame.f32_samples()[0..3];
		assert!(
			got.iter()
				.zip(expected)
				.all(|(a, b)| (a * 32. - b).abs() < 0.001),
			"frame {f}: {got:?} expected {expected:?}/32"
		);
	};
	if worker {
		assert!(render::manager_set_graph_snapshot(&p, 1))
	} else {
		assert!(render::manager_set_inline_project(&p))
	}
	for f in [7, 2, 3, 1, 4, 0, 9, 5, 6, 8] {
		check(&p, seq, f, samples(f));
	}
	super::temporal::export_ids(&p, seq, "retime", |f| {
		samples(f).map(|x| (x * 4.).round() as i64)
	});
	if !worker {
		let reopened = Project::from_xml_bytes(&p.to_xml_bytes().unwrap())
			.unwrap()
			.0
			.unwrap();
		let viewer = reopened
			.node_ids()
			.into_iter()
			.find(|n| reopened.node_kind(*n) == Some(NodeKind::Sequence))
			.unwrap();
		assert!(render::manager_set_inline_project(&reopened));
		check(&reopened, viewer, 4, samples(4));
		assert!(render::manager_set_inline_project(&p));
		editor
			.execute(EditCommand::SetClipsSpeed {
				clips: vec![host],
				speed: 2.,
			})
			.unwrap();
		check(&p, seq, 2, samples(4));
		assert!(undo());
	}
	// Fail only on a requested neighbor, not the current source frame.
	let code = p
		.effect_chain(host)
		.into_iter()
		.find(|&n| p.node_type_id(n).unwrap_or_default().ends_with(".code"))
		.unwrap();
	for (f, gain) in [(7, 0.), (8, 0.75), (9, 0.)] {
		editor
			.execute(EditCommand::UpsertNodeKeyframe {
				node: code,
				input_id: "gain".into(),
				element: -1,
				time: Rational::new(f * 1001, 24000),
				value: NodeValue::float(gain),
				interpolation: KeyframeInterpolation::Linear,
				bezier_in: (0., 0.),
				bezier_out: (0., 0.),
			})
			.unwrap();
	}
	if worker {
		assert!(render::manager_set_graph_snapshot(&p, 2));
	}
	let error =
		renderops::render_sequence_frame(&p, seq, 0, (1001, 24000), 64, 36, Some(PixelFormat::F32))
			.err()
			.expect("bad neighbor");
	assert!(error.contains(".code"), "{error}");
	for _ in 0..3 {
		assert!(undo());
	}
	// This fixture rejects negative samples. An unavailable frame must be
	// an error, never a successful diagnostic texture or a General fallback.
	key(0, -1.);
	if worker {
		assert!(render::manager_set_graph_snapshot(&p, 3));
	}
	let error =
		renderops::render_sequence_frame(&p, seq, 0, (1001, 24000), 64, 36, Some(PixelFormat::F32))
			.err()
			.expect("unavailable source");
	assert!(error.contains("SourceTime"), "{error}");

	if !worker {
		let legacy = String::from_utf8(p.to_xml_bytes().unwrap())
			.unwrap()
			.replace(RETIMER, "org.oak.test-plugin.legacy");
		let reopened = Project::from_xml_bytes(legacy.as_bytes())
			.unwrap()
			.0
			.unwrap();
		let viewer = reopened
			.node_ids()
			.into_iter()
			.find(|n| reopened.node_kind(*n) == Some(NodeKind::Sequence))
			.unwrap();
		assert!(
			reopened
				.node_ids()
				.iter()
				.any(|n| reopened.node_type_id(*n).as_deref()
					== Some("ofx:retimer:org.oak.test-plugin.legacy"))
		);
		assert!(render::manager_set_inline_project(&reopened));
		let error = renderops::render_sequence_frame(
			&reopened,
			viewer,
			0,
			(1001, 24000),
			64,
			36,
			Some(PixelFormat::F32),
		)
		.err()
		.expect("legacy retimer failure");
		assert!(error.contains("SourceTime"), "{error}");
		real_media(editor, seq);
	}
}
// Write two deterministic 25 fps clips. At 24000/1001 fps, source
// frames 24 and 25 lie in media frames 25 and 26, past the first slip.
fn real_media(editor: &EditorSession, seq: NodeId) {
	use std::io::Write;
	Config::global()
		.set_bool("UseProxyMedia", true)
		.expect("enable proxy decoding for this test");
	let base = std::env::var("OAK_TEST_PROJECT").unwrap();
	let write = |path: &Path, bright: usize| {
		let mut file = std::fs::File::create(path).unwrap();
		writeln!(file, "YUV4MPEG2 W64 H36 F25:1 Ip A1:1 C420jpeg").unwrap();
		for f in 0..48 {
			writeln!(file, "FRAME").unwrap();
			file.write_all(&[if f == bright { 235 } else { 16 }; 64 * 36])
				.unwrap();
			file.write_all(&[128; 64 * 18]).unwrap();
		}
	};
	let original = Path::new(&base).with_extension("original.y4m");
	write(&original, 25);
	let original = original.to_str().unwrap().to_owned();
	let p = editor.project();
	let footage = p.import_footage(&original).unwrap();
	let host = editor
		.execute(EditCommand::PlaceFootageClip {
			footage,
			kind: TrackKind::Video,
			track_index: 0,
			in_ts: 20,
			out_ts: 56,
			media_in_ts: 3,
		})
		.unwrap()
		.primary
		.unwrap();
	let effect = editor
		.execute(EditCommand::EffectInsert {
			host,
			index: 0,
			type_id: RETIMER.into(),
		})
		.unwrap()
		.primary
		.unwrap();
	editor
		.execute(EditCommand::SetNodeStandardValue {
			node: effect,
			input_id: "SourceTime".into(),
			element: -1,
			value: NodeValue::float(24.5),
		})
		.unwrap();
	let sample = |p: &Project, viewer, expected: [f32; 3]| {
		assert!(render::manager_set_inline_project(p));
		let renderops::RenderedFrame::Sdk(frame) = renderops::render_sequence_frame(
			p,
			viewer,
			22,
			(1001, 24000),
			64,
			36,
			Some(PixelFormat::F32),
		)
		.unwrap();
		let got = &frame.f32_samples()[..3];
		assert!(
			got.iter().zip(expected).all(|(x, y)| (x - y).abs() < 0.06),
			"{got:?} expected {expected:?}"
		);
	};
	sample(&p, seq, [1., 0.5, 0.]);
	let cache = Path::new(&base)
		.parent()
		.unwrap()
		.to_string_lossy()
		.into_owned();
	let task = editor
		.generate_proxy(footage, &cache)
		.expect("generate proxy");
	assert!(task.wait(), "proxy generation failed: {}", task.error());
	assert!(
		editor.complete_proxy(footage, &task, true),
		"associate generated proxy"
	);
	let proxy = editor.proxy_path(footage).expect("proxy path");
	write(Path::new(&proxy), 26);
	let assert_proxy = |p: &Project| {
		let xml = String::from_utf8(p.to_xml_bytes().unwrap()).unwrap();
		assert!(
			xml.contains(r#"<proxy enabled="1" state="ready" stream="0""#),
			"proxy is not enabled for the original stream: {xml}"
		);
		assert!(
			xml.contains(&format!(">{proxy}</proxy>")),
			"proxy path was not persisted: {xml}"
		);
	};
	assert_proxy(&p);
	let reopened = Project::from_xml_bytes(&p.to_xml_bytes().unwrap())
		.unwrap()
		.0
		.unwrap();
	assert_proxy(&reopened);
	let viewer = reopened
		.node_ids()
		.into_iter()
		.find(|n| reopened.node_kind(*n) == Some(NodeKind::Sequence))
		.unwrap();
	sample(&reopened, viewer, [0., 0.5, 1.]);
}
