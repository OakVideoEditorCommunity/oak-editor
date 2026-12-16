// Oak Video Editor - Non-Linear Video Editor
// Copyright (C) 2026 Oak Team

use oak_node::track::TrackType;
use oak_node::value::NodeValue;
use oakapp::oakui::{graphops, renderops::*};
use std::sync::Mutex;

static TEST_LOCK: Mutex<()> = Mutex::new(());

#[test]
fn every_video_and_audio_track_contributes_to_playback() {
	let _guard = TEST_LOCK.lock().unwrap_or_else(|e| e.into_inner());
	assert!(ensure_render_manager());
	let project = graphops::create_project();
	let seq = graphops::create_sequence(&project, "Multi-track playback");
	let green = std::env::temp_dir().join(format!("oakapp_mt_green_{}.mp4", std::process::id()));
	let red = std::env::temp_dir().join(format!("oakapp_mt_red_{}.mp4", std::process::id()));
	let blue = std::env::temp_dir().join(format!("oakapp_mt_blue_{}.mp4", std::process::id()));
	oak_codec::testmedia::write_test_clip_solid(&green, 64, 64, 10, 10, [0.0, 1.0, 0.0, 1.0])
		.expect("green clip");
	oak_codec::testmedia::write_test_clip_solid(&red, 64, 64, 10, 10, [1.0, 0.0, 0.0, 1.0])
		.expect("red clip");
	oak_codec::testmedia::write_test_clip_solid(&blue, 64, 64, 10, 10, [0.0, 0.0, 1.0, 1.0])
		.expect("blue clip");
	let tone = std::env::temp_dir().join(format!("oakapp_mt_tone_{}.mp4", std::process::id()));
	oak_codec::testmedia::write_test_clip(&tone, 64, 64, 10, 10).expect("audio clip");
	let green_footage = graphops::import_footage(&project, &green).unwrap();
	let red_footage = graphops::import_footage(&project, &red).unwrap();
	let blue_footage = graphops::import_footage(&project, &blue).unwrap();
	let tone_footage = graphops::import_footage(&project, &tone).unwrap();
	graphops::add_track(&project, seq, TrackType::Video).expect("third video track");
	graphops::add_track(&project, seq, TrackType::Audio).expect("third audio track");
	graphops::place_footage_clip(&project, seq, green_footage, TrackType::Video, 0, 0, 10, 0)
		.expect("bottom video track");
	let middle =
		graphops::place_footage_clip(&project, seq, red_footage, TrackType::Video, 1, 0, 10, 0)
			.expect("middle video track");
	let top =
		graphops::place_footage_clip(&project, seq, blue_footage, TrackType::Video, 2, 0, 10, 0)
			.expect("top video track");
	for clip in [middle, top] {
		let opacity = oakapp::oakui::effectchain::insert(
			&project,
			clip,
			usize::MAX,
			"org.olivevideoeditor.Olive.opacity",
		)
		.expect("opacity on an upper track");
		oakapp::oakui::effectchain::set_input_value(
			&project,
			opacity,
			"opacity_in",
			NodeValue::Float(0.5),
		)
		.expect("half opacity");
	}
	graphops::place_footage_clip(&project, seq, tone_footage, TrackType::Audio, 0, 0, 10, 0)
		.expect("first audio track");
	graphops::place_footage_clip(&project, seq, tone_footage, TrackType::Audio, 1, 0, 10, 0)
		.expect("second audio track");
	graphops::place_footage_clip(&project, seq, tone_footage, TrackType::Audio, 2, 0, 10, 0)
		.expect("third audio track");

	let tb = graphops::sequence_time_base(&graphops::lock(&project).graph, seq).unwrap();
	let time = graphops::ts_to_rational(0, tb);
	let frame = render_sequence_frame(&project, seq, 0, tb, 64, 64, None)
		.expect("render all three video tracks");
	let (image, _scope, _samples) = frame.to_display().expect("display frame");
	let bytes = image.as_bytes(0).expect("frame bytes");
	assert!(
		bytes.chunks_exact(4).all(|px| px[0] > 5 && px[1] > 5 && px[2] > 5),
		"all three video tracks must contribute to the picture"
	);
	assert_eq!(
		audio_montage(
			&project,
			seq,
			oak_core::TimeRange::new(time, oak_core::Rational::new(1, 1)),
		)
		.len(),
		3,
		"all three audio tracks must be present in the montage"
	);
	let all = render_audio_range(&project, seq, 0, 1, tb).expect("mix all audio tracks");
	let audio_tracks = graphops::track_ids(&graphops::lock(&project).graph, seq, TrackType::Audio);
	graphops::remove_track(&project, audio_tracks[1]).expect("remove the second audio track");
	graphops::remove_track(&project, audio_tracks[2]).expect("remove the third audio track");
	let one = render_audio_range(&project, seq, 0, 1, tb).expect("mix one audio track");
	let energy =
		|audio: &RenderedAudio| audio.data.iter().map(|sample| sample * sample).sum::<f32>();
	assert!(
		energy(&all) > energy(&one) * 2.0,
		"the additional audio tracks must add audible energy (one={}, all={})",
		energy(&one),
		energy(&all)
	);

	oak_undo::global::clear().unwrap();
	let _ = std::fs::remove_file(&green);
	let _ = std::fs::remove_file(&red);
	let _ = std::fs::remove_file(&blue);
	let _ = std::fs::remove_file(&tone);
}
