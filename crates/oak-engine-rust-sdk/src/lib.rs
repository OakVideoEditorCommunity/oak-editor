//! Safe Rust SDK over the oak-engine C ABI.
//!
//! The SDK talks to the engine exclusively through its exported `extern "C"`
//! symbols — the same surface a C consumer sees. Windows links the rlib so it
//! does not depend on Cargo's MSVC import-library layout; the other platforms
//! retain the relocatable cdylib linkage.

pub mod audio;
pub mod codec;
pub mod color;
pub mod core;
pub mod effect;
pub mod node;
pub mod ofx;
pub mod otio;
pub mod plugin;
pub mod render;
pub mod state;
pub mod storage;
pub mod task;
pub mod timeline;
pub mod types;
pub mod utils;
pub mod vecs;

#[cfg(windows)]
#[used]
static OAK_ENGINE_RLIB: fn() = oak_engine::force_link;
