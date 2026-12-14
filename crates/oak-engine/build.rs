//! Relocatable cdylib naming and artifact discovery for the Rust SDK.

use std::env;

fn main() {
	// Some Cargo configurations place the cdylib and its MSVC import library
	// in this OUT_DIR instead of directly in <profile>/deps. Export the path
	// through `links` so the SDK can add it to the final linker's search path.
	let out_dir = env::var("OUT_DIR").expect("OUT_DIR is set");
	println!("cargo:engine_out={out_dir}");
	match env::var("CARGO_CFG_TARGET_OS").as_deref() {
		Ok("macos") => {
			println!("cargo:rustc-cdylib-link-arg=-Wl,-install_name,@rpath/liboak_engine.dylib");
			println!("cargo:rustc-cdylib-link-arg=-Wl,-rpath,/usr/lib");
		}
		Ok("linux") => {
			println!("cargo:rustc-cdylib-link-arg=-Wl,-soname,liboak_engine.so");
			println!("cargo:rustc-cdylib-link-arg=-Wl,-rpath,$ORIGIN");
		}
		_ => {}
	}
}
