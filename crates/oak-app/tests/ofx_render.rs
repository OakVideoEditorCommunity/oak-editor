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

//! An isolated process per backend keeps OFX discovery and worker settings
//! out of the editor's global test state.
use quercus_engine_rs::{
	edit::EditCommand,
	editor::{EditorSession, TrackKind},
	ofx,
	preview_video::{FrameOrigin, VideoPixelFormat},
	render::{self, RenderBackend},
	task,
	types::Rational,
};
use std::{path::Path, process::Command};

#[path = "ofx_render/animation.rs"]
mod animation;
#[path = "ofx_render/backend.rs"]
mod backend;
#[path = "ofx_render/depth.rs"]
mod depth;
#[path = "ofx_render/geometry.rs"]
mod geometry;
#[path = "ofx_render/intent.rs"]
mod intent;
#[path = "ofx_render/mask.rs"]
mod mask;
#[path = "ofx_render/operations.rs"]
mod operations;
#[path = "ofx_render/ordered.rs"]
mod ordered;
#[path = "ofx_render/retimer.rs"]
mod retimer;
#[path = "ofx_render/temporal.rs"]
mod temporal;
const ID: &str = "org.oak.test-plugin";

#[test]
fn oak_ofx_render() {
	if let Ok(mode) = std::env::var("OAK_OFX_TEST_CHILD") {
		run(&mode);
		return;
	}
	let root = std::env::temp_dir().join(format!(
		"oak-render-ofx-{}-{}",
		std::process::id(),
		std::time::SystemTime::now()
			.duration_since(std::time::UNIX_EPOCH)
			.unwrap()
			.as_nanos()
	));
	std::fs::create_dir(&root).unwrap();
	let (platform, lib, name) = if cfg!(target_os = "macos") {
		("MacOS", "oak_test_plugin.dylib", "plugin")
	} else if cfg!(windows) {
		("Win64", "oak_test_plugin.so", "plugin.dll")
	} else if cfg!(target_arch = "aarch64") {
		("Linux-aarch64", "oak_test_plugin.so", "plugin")
	} else {
		("Linux-x86-64", "oak_test_plugin.so", "plugin")
	};
	let dir = root.join("oak.ofx.bundle/Contents").join(platform);
	std::fs::create_dir_all(&dir).unwrap();
	std::fs::copy(Path::new(env!("OUT_DIR")).join(lib), dir.join(name)).unwrap();
	let empty = root.join("empty");
	std::fs::create_dir(&empty).unwrap();
	for mode in [
		"empty",
		"controls",
		"temporal",
		"temporal-worker",
		"ordered",
		"ordered-worker",
		"retime",
		"retime-worker",
		"mask",
		"mask-worker",
		"geometry",
		"geometry-worker",
		"depth",
		"depth-worker",
		"animation",
		"animation-worker",
		"tracker",
		"tracker-worker",
		"paint",
		"paint-worker",
		"intent-p",
		"intent-t",
		"intent-b",
		"intent-p-worker",
		"intent-t-worker",
		"intent-b-worker",
		"policy",
		"policy-worker",
		"cl-probe",
		"cl-loader",
		"cl-empty",
		"device",
		"device-worker",
		"lifecycle",
		"single",
		"inline",
		"worker",
		"missing",
	] {
		if mode.starts_with("device") && std::env::var_os("OAK_OFX_DEVICE").is_none() {
			eprintln!("SKIP {mode}: no OAK_OFX_DEVICE requested");
			continue;
		}
		let worker = if mode == "missing" {
			root.join("missing-worker")
		} else {
			env!("CARGO_BIN_EXE_quercus-worker").into()
		};
		let mut command = Command::new(std::env::current_exe().unwrap());
		command.env(
			"OAK_TEST_OVERLAY_REJECT",
			root.join(format!("{mode}.reject")),
		);
		if mode.starts_with("policy") {
			command.env_remove("QUERCUS_OFX_OPENCL");
		}
		if matches!(mode, "cl-loader" | "cl-empty") {
			if !cfg!(target_os = "linux") {
				continue;
			}
			let dir = Path::new(env!("OUT_DIR")).join(mode);
			assert!(dir.join("libOpenCL.so.1").is_file());
			let paths = std::env::var_os("LD_LIBRARY_PATH").unwrap_or_default();
			command.env(
				"LD_LIBRARY_PATH",
				std::env::join_paths(std::iter::once(dir).chain(std::env::split_paths(&paths)))
					.unwrap(),
			);
		}
		if mode.starts_with("device") || mode.starts_with("tracker") || mode.starts_with("paint") {
			command.env(
				"OAK_TEST_PLUGIN_INTERACT_MARKER",
				root.join(format!("{mode}.log")),
			);
		}
		if mode.starts_with("cl-") {
			command.env("QUERCUS_OFX_OPENCL", "1");
		}
		if matches!(mode, "single" | "lifecycle") {
			command
				.env("OAK_TEST_LIFECYCLE", root.join(format!("{mode}.txt")))
				.env("OAK_TEST_REFUSE", root.join("refuse"));
		}
		if mode == "single" {
			command.env("OAK_TEST_SINGLE", "1");
		}
		if mode.starts_with("mask") {
			command.env("OAK_TEST_PLUGIN_INTERACT_MARKER", root.join("masklog"));
		}
		if mode.starts_with("ordered") {
			command
				.env("OAK_TEST_PLUGIN_INTERACT_MARKER", root.join("trace"))
				.env("OAK_TEST_REFUSE", root.join("flag"));
		}
		let result = command
			.args(["--exact", "oak_ofx_render", "--nocapture"])
			.env("OAK_OFX_TEST_CHILD", mode)
			.env("OAK_TEST_PROJECT", root.join(format!("{mode}.txt")))
			.env("QUERCUS_WORKER_BIN", worker)
			.env(
				"OFX_PLUGIN_PATH",
				if mode == "empty" { &empty } else { &root },
			)
			.status()
			.unwrap();
		assert!(result.success(), "{mode} render failed");
	}
	std::fs::remove_dir_all(root).unwrap();
}

fn run(mode: &str) {
	let lifecycle = matches!(mode, "lifecycle" | "single");
	if mode == "empty" {
		assert!(ofx::scan_path(&std::env::var("OFX_PLUGIN_PATH").unwrap()));
		assert_eq!(ofx::plugin_count(), 0);
		assert_eq!(ofx::register_plugin_nodes(), 0);
		ofx::install_render_executor();
		let session = EditorSession::new().unwrap();
		session.create_sequence("No plugins").unwrap();
		session.close();
		drop(session);
		ofx::shutdown();
		return;
	}

	if mode == "missing" {
		assert!(!render::manager_init(RenderBackend::Processes));
		assert!(render::manager_init(RenderBackend::Pipeline));
		render::manager_shutdown();
		return;
	}
	assert!(ofx::scan_path(&std::env::var("OFX_PLUGIN_PATH").unwrap()));
	assert!(ofx::plugins().iter().any(|p| p.identifier == ID));
	ofx::register_plugin_nodes();
	ofx::install_render_executor();
	let worker = mode.ends_with("worker");
	assert!(render::manager_init(if worker {
		RenderBackend::Processes
	} else {
		RenderBackend::Threads
	}));
	let editor = EditorSession::new().unwrap();
	let sequence = editor.create_sequence("Smoke").unwrap();
	let project = editor.project();
	assert!(project.sequence_set_video_params(sequence, 640, 360, 24000, 1001));
	let operation = mode.starts_with("tracker") || mode.starts_with("paint");
	let media = if operation {
		operations::media()
	} else if mode.starts_with("intent-") {
		intent::media(mode)
	} else {
		concat!(env!("CARGO_MANIFEST_DIR"), "/tests/demo.mp4").into()
	};
	let footage = project.import_footage(&media).unwrap();
	let host = editor
		.execute(EditCommand::PlaceFootageClip {
			footage,
			kind: TrackKind::Video,
			track_index: 0,
			in_ts: 0,
			out_ts: 10,
			media_in_ts: 3,
		})
		.unwrap()
		.primary
		.unwrap();
	assert!(
		(oakapp::oakui::ofx::update_project(&project, sequence).unwrap() - 1001. / 2400.).abs()
			< 1e-9
	);
	if operation
		|| mode.starts_with("animation")
		|| mode.starts_with("intent-")
		|| backend::mode(mode)
		|| mode.starts_with("depth")
		|| mode.starts_with("geometry")
		|| mode.starts_with("mask")
		|| mode.starts_with("temporal")
		|| mode.starts_with("ordered")
		|| mode.starts_with("retime")
	{
		if mode.starts_with("intent-") {
			intent::check(&editor, sequence, host, worker, mode);
		} else if mode.starts_with("animation") {
			animation::check(&editor, sequence, host, worker, mode);
		} else if operation {
			operations::check(&editor, sequence, host, worker, mode);
		} else if backend::mode(mode) {
			backend::check(&editor, sequence, host, worker, mode);
		} else if mode.starts_with("depth") {
			depth::check(&editor, sequence, host, worker);
		} else if mode.starts_with("geometry") {
			geometry::check(&editor, sequence, host, worker);
		} else if mode.starts_with("ordered") {
			ordered::check(&editor, sequence, host, footage, worker);
		} else if mode.starts_with("mask") {
			mask::check(&editor, sequence, host, worker);
		} else if mode.starts_with("retime") {
			retimer::check(&editor, sequence, host, worker);
		} else {
			temporal::check(&editor, sequence, host, worker);
		}
		drop(project);
		editor.close();
		drop(editor);
		render::manager_shutdown();
		ofx::shutdown();
		return;
	}
	if mode == "controls" {
		check_controls(&editor, host);
		drop(project);
		editor.close();
		drop(editor);
		render::manager_shutdown();
		ofx::shutdown();
		return;
	}
	if lifecycle {
		let single = mode == "single";
		let handle = check_lifecycle(&editor, host, single);
		let log =
			|| std::fs::read_to_string(std::env::var_os("OAK_TEST_LIFECYCLE").unwrap()).unwrap();
		let pending = if !single {
			assert!(render::manager_set_inline_project(&project));
			let task = task::render_video(
				&project,
				sequence,
				Rational::new(0, 1),
				(64, 36),
				VideoPixelFormat::F32Rgba,
			)
			.unwrap();
			let start = std::time::Instant::now();
			while !log()
				.lines()
				.any(|line| line == "OfxImageEffectActionRender")
			{
				assert!(start.elapsed().as_secs() < 10, "{}", log());
				std::thread::sleep(std::time::Duration::from_millis(5));
			}
			task.cancel();
			render::manager_clear_graph_snapshot();
			Some(task)
		} else {
			None
		};
		drop(project);
		editor.close();
		drop(editor);
		if let Some(task) = pending {
			let _ = task.wait();
			drop(task);
		}
		render::manager_shutdown();
		assert_eq!(ofx::persistent_message_count(handle), None);
		let next = EditorSession::new().unwrap();
		assert_eq!(ofx::instance_count(), 0);
		next.close();
		drop(next);
		ofx::shutdown();
		let records = log();
		assert_eq!(
			records
				.lines()
				.filter(|line| *line == "OfxActionCreateInstance")
				.count(),
			records
				.lines()
				.filter(|line| *line == "OfxActionDestroyInstance")
				.count(),
			"{records}"
		);
		return;
	}
	editor
		.execute(EditCommand::EffectInsert {
			host,
			index: 0,
			type_id: ID.into(),
		})
		.unwrap();
	let path = std::env::var_os("OAK_TEST_PROJECT").unwrap();
	let log = std::fs::read_to_string(&path).unwrap();
	assert!(
		log.lines()
			.any(|line| line.starts_with("create 640 360 23.976023976 1 10 1")),
		"{log}"
	);
	assert!(
		log.lines()
			.any(|line| line == "source 25 0 424 -1 0 9 0 OfxBitDepthByte OfxImageComponentRGBA"),
		"{log}"
	);
	let other = editor.create_sequence("Other").unwrap();
	assert!(project.sequence_set_video_params(other, 320, 240, 25, 1));
	assert!(project.sequence_set_pixel_aspect(other, 5, 4));
	assert!(editor.set_current_sequence(other));
	let second = editor
		.execute(EditCommand::PlaceFootageClip {
			footage,
			kind: TrackKind::Video,
			track_index: 0,
			in_ts: 0,
			out_ts: 6,
			media_in_ts: 1,
		})
		.unwrap()
		.primary
		.unwrap();
	editor
		.execute(EditCommand::SetClipsSpeed {
			clips: vec![second],
			speed: 2.0,
		})
		.unwrap();
	assert_eq!(
		oakapp::oakui::ofx::update_project(&project, other),
		Some(6. / 25.)
	);
	editor
		.execute(EditCommand::EffectInsert {
			host: second,
			index: 0,
			type_id: ID.into(),
		})
		.unwrap();
	if worker {
		assert!(render::manager_set_graph_snapshot(&project, 1));
	} else {
		assert!(render::manager_set_inline_project(&project));
	}
	for (target, at, expected) in [
		(
			sequence,
			Rational::new(1001, 24000),
			"640 360 23.976023976 1 10 1",
		),
		(other, Rational::new(2, 25), "400 240 25 1.25 6 1"),
		(sequence, Rational::new(0, 1), "640 360 23.976023976 1 10 1"),
	] {
		let before = std::fs::metadata(&path).unwrap().len() as usize;
		let task =
			task::render_video(&project, target, at, (64, 36), VideoPixelFormat::F32Rgba).unwrap();
		let inactive = if target == sequence { other } else { sequence };
		oakapp::oakui::ofx::update_project(&project, inactive).unwrap();
		assert!(task.wait(), "{}", task.error());
		let frame = task.take_video().unwrap();
		assert_eq!(
			frame.info().origin,
			if worker {
				FrameOrigin::SharedMemory
			} else {
				FrameOrigin::Cpu
			}
		);
		let samples = frame.f32_samples();
		assert_eq!(samples.len(), 64 * 36 * 4);
		let center = &samples[(18 * 64 + 32) * 4..][..4];
		for (v, want) in center.iter().zip([0.5, 0.5, 0.5, 1.]) {
			assert!((v - want).abs() < 1e-4, "center {center:?}");
		}

		let log = std::fs::read_to_string(&path).unwrap();
		let records = &log[before..];
		let renders: Vec<_> = records
			.lines()
			.filter_map(|s| s.strip_prefix("render "))
			.collect();
		assert!(
			!renders.is_empty() && renders.iter().all(|s| *s == expected),
			"{records}"
		);
		let (frame, last) = if target == other {
			(2, 5)
		} else if at.num == 0 {
			(0, 9)
		} else {
			(1, 9)
		};
		let expected_source =
			format!("source 25 0 424 {frame} 0 {last} 0 OfxBitDepthFloat OfxImageComponentRGBA");
		assert!(
			records.lines().any(|line| line == expected_source),
			"{records}"
		);
	}
	let log = std::fs::read_to_string(&path).unwrap();
	if !worker {
		let output = Path::new(&path).with_extension("mp4");
		let params = task::EncodingParams {
			format: quercus_engine_rs::codec::Format::MPEG4Video as i32,
			video_enabled: true,
			video_codec: quercus_engine_rs::codec::Codec::H264 as i32,
			video_width: 640,
			video_height: 360,
			video_time_base_num: 1001,
			video_time_base_den: 24000,
			export_length_num: 1001,
			export_length_den: 12000,
			..Default::default()
		};
		let export = task::export(&project, sequence, output.to_str().unwrap(), &params).unwrap();
		assert!(export.wait(), "{}", export.error());
		let after = std::fs::read_to_string(&path).unwrap();
		assert!(
			after[log.len()..]
				.lines()
				.any(|line| line == "render 640 360 23.976023976 1 10 0"),
			"{after}"
		);
	}
	render::manager_shutdown();
	let saved = Path::new(&path).with_extension("ove");
	let saved = saved.to_str().unwrap();
	assert!(project.save(Some(saved)));
	for cleared in [false, true] {
		if cleared {
			oakapp::oakui::ofx::clear_project();
		} else {
			ofx::set_project_metadata(ofx::OfxProjectMetadata {
				width: 123.,
				height: 456.,
				interactive: true,
				..Default::default()
			});
		}
		let before = std::fs::metadata(&path).unwrap().len() as usize;
		let reopened = quercus_engine_rs::node::Project::load(saved).unwrap();
		let log = std::fs::read_to_string(&path).unwrap();
		let reopened_log = &log[before..];
		for record in [
			"create 640 360 23.976023976 1 10 1",
			"create 400 240 25 1.25 6 1",
			"source 25 0 424 -1 0 9 0 OfxBitDepthByte OfxImageComponentRGBA",
			"source 25 0 424 -1 0 5 0 OfxBitDepthByte OfxImageComponentRGBA",
		] {
			assert!(
				reopened_log.lines().any(|line| line == record),
				"{reopened_log}"
			);
		}
		assert!(!reopened_log.contains("create 123 "));
		drop(reopened);
	}
	drop(project);
	editor.close();
	drop(editor);
	ofx::shutdown();
}

fn check_lifecycle(
	editor: &EditorSession,
	host: quercus_engine_rs::node::NodeId,
	single: bool,
) -> u64 {
	use quercus_engine_rs::node::{Project, redo, undo, undo_clear, undo_index};
	let project = editor.project();
	let path = std::env::var_os("OAK_TEST_PROJECT").unwrap();
	let marker = || std::fs::read_to_string(&path).unwrap();
	let insert = || {
		editor.execute(EditCommand::EffectInsert {
			host,
			index: 0,
			type_id: ID.into(),
		})
	};
	assert_eq!(project.effect_chain(host).len(), 1);
	let chain = |clip| {
		project
			.effect_chain(clip)
			.into_iter()
			.filter(|&node| project.effect_input_id(node).is_some())
			.collect::<Vec<_>>()
	};
	let before = undo_index();
	insert().unwrap();
	assert_eq!(undo_index(), before + 1);
	let effect = chain(host)[0];
	let handle = project.plugin_instance_handle(effect).unwrap();
	let edits = marker().len();
	let before = undo_index();
	editor
		.execute(EditCommand::SetNodeTextValue {
			node: effect,
			input_id: "label".into(),
			element: -1,
			value: "edited".into(),
		})
		.unwrap();
	assert_eq!(undo_index(), before + 1);
	let log = marker();
	let actions = log[edits..]
		.lines()
		.filter(|line| line.contains("Instance"))
		.collect::<Vec<_>>();
	assert_eq!(
		actions,
		[
			"OfxActionBeginInstanceEdit",
			"OfxActionBeginInstanceChanged",
			"OfxActionInstanceChanged",
			"OfxActionEndInstanceChanged",
			"OfxActionEndInstanceEdit"
		]
	);
	assert_eq!(
		ofx::persistent_message(handle, 0).unwrap().content,
		"Fixture warning"
	);
	editor
		.execute(EditCommand::EffectSetEnabled {
			effect,
			enabled: false,
		})
		.unwrap();
	assert!(!project.effect_is_enabled(effect));
	assert!(undo());
	assert!(project.effect_is_enabled(effect));
	assert!(redo());
	assert!(!project.effect_is_enabled(effect));
	assert!(undo());
	let before = undo_index();
	let duplicate = || editor.execute(EditCommand::DuplicateClips { clips: vec![host] });
	editor
		.execute(EditCommand::CopyClips { clips: vec![host] })
		.unwrap();
	let fail = std::env::var_os("OAK_TEST_REFUSE").unwrap();
	std::fs::write(&fail, []).unwrap();
	assert!(
		editor
			.execute(EditCommand::CopyClips { clips: vec![host] })
			.is_err()
	);
	std::fs::remove_file(&fail).unwrap();
	assert_eq!(undo_index(), before);
	assert_eq!(chain(host), vec![effect]);
	let paste = || editor.execute(EditCommand::PasteClips { playhead_ts: 21 });
	if single {
		assert!(insert().is_err());
		assert!(duplicate().is_err());
		assert!(paste().is_err());
		assert_eq!(undo_index(), before);
		assert_eq!(chain(host), vec![effect]);
	} else {
		for result in [duplicate(), paste()] {
			let copy = result.unwrap().ids[0];
			let copied = chain(copy);
			assert_eq!(copied.len(), 1);
			assert_ne!(project.plugin_instance_handle(copied[0]).unwrap(), handle);
		}
		assert_eq!(undo_index(), before + 2);
		assert!(undo());
		assert!(redo());
		assert!(undo());
		assert!(undo());
	}
	editor
		.execute(EditCommand::EffectRemove { host, effect })
		.unwrap();
	assert_eq!(project.effect_chain(host).len(), 1);
	assert!(undo());
	assert_eq!(chain(host), vec![effect]);
	assert_eq!(project.plugin_instance_handle(effect), Some(handle));
	assert!(redo());
	assert_eq!(project.effect_chain(host).len(), 1);
	assert!(undo());
	assert!(undo_clear());
	if !single {
		let saved = Path::new(&path).with_extension("ove");
		let saved = saved.to_str().unwrap();
		assert!(project.save(Some(saved)));
		let loaded = Project::load(saved).unwrap();
		let offset = marker().len();
		assert!(loaded.save(Some(saved)));
		let log = marker();
		assert!(log[offset..].contains("restored-bytes"), "{log}");
		drop(loaded);
	}
	let log = marker();
	assert!(log.contains("OfxActionSyncPrivateData"), "{log}");
	handle
}

fn check_controls(editor: &EditorSession, host: quercus_engine_rs::node::NodeId) {
	use quercus_engine_rs::node::{Project, redo, undo, undo_index};
	let p = editor.project();
	for _ in 0..2 {
		editor
			.execute(EditCommand::EffectInsert {
				host,
				index: 0,
				type_id: format!("{ID}.interact"),
			})
			.unwrap();
	}
	let nodes = p
		.effect_chain(host)
		.into_iter()
		.filter(|&n| p.plugin_instance_handle(n).is_some())
		.collect::<Vec<_>>();
	assert_eq!(nodes.len(), 2);
	let handles = nodes
		.iter()
		.map(|&n| p.plugin_instance_handle(n).unwrap())
		.collect::<Vec<_>>();
	let gain = |i: usize| p.standard_value(nodes[i], "gain", -1).unwrap().f[0];
	let count = ofx::instance_count();
	let overlay = ofx::create_interact(handles[0]).unwrap();
	let a = ofx::create_parameter_interact(handles[0], "gain").unwrap();
	let b = ofx::create_parameter_interact(handles[1], "gain").unwrap();
	assert_eq!(ofx::instance_count(), count);
	assert!(ofx::create_parameter_interact(handles[0], "label").is_none());
	assert_eq!(a.parameter_size(), Some((120., 60.)));
	assert!(overlay.parameter_size().is_none());
	if std::env::var_os("OAK_GPU_TESTS").is_some() {
		assert!(oakapp::oakui::ofx::draw_control(&a, 240, 120, 2., 0.).is_some());
		assert_eq!(a.parameter_size(), Some((240., 120.)));
		assert_eq!(b.parameter_size(), Some((120., 60.)));
	}
	let before = undo_index();
	assert_eq!(a.idle_at(1.), 0);
	assert_ne!(a.idle_at(f64::NAN), 0);
	a.gain_focus(0.);
	let scale = a.parameter_size().unwrap().0 / 120.;
	assert_eq!(a.pen_down((20. * scale, 20.), 0.), 0);
	assert!(a.take_redraw());
	assert_eq!(a.pen_motion((80. * scale, 20.), true, 0.), 0);
	assert_eq!(a.pen_up((80. * scale, 20.), 0.), 0);
	assert_eq!(undo_index(), before + 1);
	assert_eq!((gain(0), gain(1)), (0.8, 0.));
	assert!(undo());
	assert_eq!(gain(0), 0.);
	assert!(redo());
	assert_eq!(gain(0), 0.8);
	assert_eq!(b.pen_down((25., 20.), 0.), 0);
	b.lose_focus(0.);
	b.destroy();
	assert_eq!(undo_index(), before + 2);
	assert!(undo());
	assert_eq!(gain(1), 0.);
	let other = ofx::create_parameter_interact(handles[1], "gain").unwrap();
	assert_eq!(other.pen_down((55., 20.), 0.), 0);
	other.destroy();
	assert_eq!(gain(1), 0.55);
	assert!(undo());
	assert_eq!(gain(1), 0.);
	let path = Path::new(&std::env::var_os("OAK_TEST_PROJECT").unwrap()).with_extension("ove");
	let path = path.to_str().unwrap();
	assert!(p.save(Some(path)));
	let loaded = Project::load(path).unwrap();
	let mut gains = loaded
		.node_ids()
		.into_iter()
		.filter_map(|n| loaded.standard_value(n, "gain", -1).map(|v| v.f[0]))
		.collect::<Vec<_>>();
	gains.sort_by(f64::total_cmp);
	assert_eq!(gains, vec![0., 0.8]);
}
