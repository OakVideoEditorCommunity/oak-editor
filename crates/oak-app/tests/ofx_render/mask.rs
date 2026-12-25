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
use oakapp::oakui::{effectchain, engine::EffectValue, renderops};
use quercus_engine_rs::{
	node::{NodeId, NodeKind, Project, redo, undo},
	types::PixelFormat,
};
use std::io::Write;

// 25 fps alpha with transparent margins. The host's three-frame trim
// places sequence zero at source frame three.
pub(super) fn media(name: &str, animated: bool) -> String {
	let path = Path::new(&std::env::var_os("OAK_TEST_PROJECT").unwrap())
		.with_extension(format!("{name}.y4m"));
	let mut file = std::fs::File::create(&path).unwrap();
	writeln!(file, "YUV4MPEG2 W64 H36 F25:1 Ip A5:4 C444alpha").unwrap();
	for f in 0..32 {
		writeln!(file, "FRAME").unwrap();
		file.write_all(&[128; 64 * 36 * 3]).unwrap();
		let mut alpha = [0; 64 * 36];
		for row in alpha.chunks_mut(64) {
			row[12..52].fill(if animated { [0, 128, 255][f % 3] } else { 255 });
		}
		file.write_all(&alpha).unwrap();
	}
	path.to_str().unwrap().to_owned()
}
pub(super) fn check(editor: &EditorSession, seq: NodeId, host: NodeId, worker: bool) {
	let p = editor.project();
	let animated = p.import_footage(&media("animated", true)).unwrap();
	let white = p.import_footage(&media("white", false)).unwrap();
	let insert = || {
		editor
			.execute(EditCommand::EffectInsert {
				host,
				index: 0,
				type_id: format!("{ID}.mask"),
			})
			.unwrap()
			.primary
			.unwrap()
	};
	let effect = insert();
	let param = |node| {
		effectchain::params_from_sdk_at(
			&editor.parameters(node).unwrap(),
			&format!("{ID}.mask"),
			Some(&p),
			node,
			None,
			(1001, 24000),
		)
		.into_iter()
		.find(|p| p.input_id == "MatteA")
		.unwrap()
	};
	let set = |node, source: Option<NodeId>| {
		let options = effectchain::combo_options(&param(node));
		let choice = source
			.map(|id| {
				options
					.iter()
					.find(|s| s.ends_with(&format!("[#{}]", id.raw())))
					.unwrap()
			})
			.unwrap_or(&options[0]);
		effectchain::set_sdk_input_value_at_time(
			editor,
			node,
			"MatteA",
			Rational::new(0, 1),
			EffectValue::StrCombo(choice.clone()),
		)
		.unwrap();
	};
	let revision = std::cell::Cell::new(0);
	let snapshot = |p: &Project| {
		revision.set(revision.get() + 1);
		if worker {
			assert!(render::manager_set_graph_snapshot(p, revision.get()));
		} else {
			assert!(render::manager_set_inline_project(p));
		}
	};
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
		let got = &frame.f32_samples()[..3];
		assert!(
			got.iter().zip(expected).all(|(x, y)| (x - y).abs() < 0.01),
			"{f} got {got:?} expected {expected:?}"
		);
	};
	let sample = |f: i64| {
		[[0., 0., 1.], [0.5, 0., 1.], [1., 0., 1.]]
			[(((f + 3) * 1001 * 25 + 12000) / 24000) as usize % 3]
	};
	snapshot(&p);
	check(&p, seq, 0, [0.; 3]);
	assert!(
		editor
			.execute(EditCommand::Connect {
				from: effect,
				to: effect,
				input_id: "MatteA".into()
			})
			.is_err()
	);
	set(effect, Some(animated));
	snapshot(&p);
	for f in [0, 1, 2, 7, 4, 0, 9, 5] {
		check(&p, seq, f, sample(f));
	}
	super::temporal::export_ids(&p, seq, "mask", |f| sample(f).map(|x| (32. * x) as i64));
	let marker = std::env::var("OAK_TEST_PLUGIN_INTERACT_MARKER").unwrap();
	std::fs::write(&marker, "").unwrap();
	let pending =
		renderops::submit_video_frame(&p, seq, 4, (1001, 24000), 96, 54, Some(PixelFormat::F32))
			.unwrap();
	let limit = std::time::Instant::now() + std::time::Duration::from_secs(5);
	while !std::fs::read_to_string(&marker)
		.unwrap()
		.contains("mask active")
	{
		assert!(
			std::time::Instant::now() < limit,
			"render did not reach the mask {:?} {}",
			pending.state(),
			pending.error()
		);
		std::thread::sleep(std::time::Duration::from_millis(3));
	}
	pending.cancel();
	assert!(!pending.wait());
	assert!(pending.take_video().is_none());
	editor
		.execute(EditCommand::ReplaceFootage {
			footage: animated,
			path: media("replacement", false),
		})
		.unwrap();
	snapshot(&p);
	check(&p, seq, 0, [1., 0., 1.]);
	assert!(undo());
	snapshot(&p);
	check(&p, seq, 0, sample(0));
	set(effect, Some(white));
	snapshot(&p);
	check(&p, seq, 0, [1., 0., 1.]);
	assert!(undo());
	snapshot(&p);
	check(&p, seq, 0, sample(0));
	assert!(redo());
	snapshot(&p);
	check(&p, seq, 0, [1., 0., 1.]);
	set(effect, None);
	snapshot(&p);
	check(&p, seq, 0, [0.; 3]);
	assert!(undo());
	assert!(redo());
	editor
		.execute(EditCommand::DeleteEntry { node: white })
		.unwrap();
	snapshot(&p);
	check(&p, seq, 0, [0.; 3]);
	assert!(undo());
	assert!(undo());
	snapshot(&p);
	check(&p, seq, 0, [1., 0., 1.]);
	let reopened = Project::from_xml_bytes(&p.to_xml_bytes().unwrap())
		.unwrap()
		.0
		.unwrap();
	let viewer = reopened
		.node_ids()
		.into_iter()
		.find(|n| reopened.node_kind(*n) == Some(NodeKind::Sequence))
		.unwrap();
	snapshot(&reopened);
	check(&reopened, viewer, 0, [1., 0., 1.]);
	let second = insert();
	set(second, Some(animated));
	snapshot(&p);
	assert_ne!(param(effect).value, param(second).value);
	super::temporal::export_ids(&p, seq, "reconnected", |_| [32, 0, 32]);
	editor
		.execute(EditCommand::EffectSetEnabled {
			effect,
			enabled: false,
		})
		.unwrap();
	snapshot(&p);
	check(&p, seq, 1, sample(1));
	super::temporal::export_ids(&p, seq, "second", |f| sample(f).map(|x| (32. * x) as i64));
	assert!(undo());
	snapshot(&p);
	check(&p, seq, 0, [1., 0., 1.]);
	set(effect, None);
	snapshot(&p);
	check(&p, seq, 0, [0.; 3]);

	super::temporal::export_ids(&p, seq, "disconnected", |_| [0; 3]);

	let bad = editor
		.execute(EditCommand::EffectInsert {
			host,
			index: 0,
			type_id: format!("{ID}.badmask"),
		})
		.unwrap()
		.primary
		.unwrap();
	set(bad, Some(white));
	snapshot(&p);
	let err =
		renderops::render_sequence_frame(&p, seq, 0, (1001, 24000), 64, 36, Some(PixelFormat::F32))
			.err()
			.expect("invalid temporal mask must fail");
	assert!(err.contains("mask"), "{err}");
}
