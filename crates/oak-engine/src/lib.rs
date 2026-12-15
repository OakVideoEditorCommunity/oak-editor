pub mod audio;
pub mod codec;
pub mod colorproc;
pub mod corestate;
pub mod coretypes;
pub mod coreutil;
pub mod effect;
pub mod handle;
pub mod node;
pub mod ofx;
pub mod otio;
pub mod plugin;
pub mod render;
pub mod storage;
pub mod task;
pub mod timeline;
pub mod undo;
pub mod vecs;

/// Keeps the rlib linked when a Windows SDK consumer only references the C ABI.
pub fn force_link() {}
