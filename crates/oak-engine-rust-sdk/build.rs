// `#[link(name = "oak_engine")]` needs the linker to find the engine
// cdylib. Cargo builds it into the dependency dir but passes that dir only to
// rustc (`-L dependency=`), not to the system linker. Cargo also hashes
// dependency cdylibs (`liboak_engine-<hash>.dylib`), which the plain
// `-loak_engine` cannot find, so stage a canonical copy in OUT_DIR.
use std::path::{Path, PathBuf};

fn main() {
	if std::env::var("CARGO_CFG_TARGET_OS").as_deref() == Ok("linux") {
		println!("cargo:rustc-link-arg=-Wl,-rpath,$ORIGIN");
	}
	// docs.rs builds without the native engine (see Cargo.toml features).
	if std::env::var_os("DOCS_RS").is_some() {
		return;
	}
	let out_dir = std::env::var("OUT_DIR").expect("OUT_DIR is set for build scripts");
	// Build-script OUT_DIR layouts differ between plain cargo
	// (target/<profile>/build/<pkg>-<hash>/out) and instrumented builds
	// (target/llvm-cov-target/<profile>/build/<pkg>/<hash>/out): locate the
	// `build` component and use its parent instead of counting ancestors.
	let profile_dir = Path::new(&out_dir)
		.ancestors()
		.find(|path| path.file_name().is_some_and(|name| name == "build"))
		.and_then(Path::parent)
		.expect("OUT_DIR contains target/<profile>/build");
	let deps = profile_dir.join("deps");

	let mut artifact = None;
	if let Ok(engine_out) = std::env::var("DEP_OAK_ENGINE_NATIVE_ENGINE_OUT") {
		println!("cargo:rustc-link-search=native={engine_out}");
		artifact = find_engine_artifact(Path::new(&engine_out));
	}
	if artifact.is_none() {
		artifact = find_engine_artifact(&deps)
			.or_else(|| find_engine_artifact(&profile_dir.join("build")));
	}

	let link_dir = match artifact.as_ref() {
		Some(path) => {
			let dir = stage_engine_artifact(path, Path::new(&out_dir));
			// Also expose the dylib next to the final binaries and test
			// binaries, so an application rpath of @loader_path/$ORIGIN
			// works without knowing Cargo's hashed artifact path.
			// On Windows Cargo's own cdylib output is the unhashed
			// oak_engine.dll in deps; copying there would collide with
			// the engine link step. The profile copy is enough for the exe,
			// and deps already gets the engine DLL from Cargo.
			#[cfg(not(target_os = "windows"))]
			publish_runtime_copy(&dir.join(canonical_name()), &profile_dir.join("deps"));
			publish_runtime_copy(&dir.join(canonical_name()), &profile_dir);
			// Windows has no rpath: the SDK's test executables live directly
			// in OUT_DIR, so the runtime DLL must also be beside them.
			#[cfg(target_os = "windows")]
			publish_runtime_copy(&dir.join(canonical_name()), Path::new(&out_dir));
			dir
		}
		None => {
			// Let the linker report the missing library with a search path
			// that at least points at the dependency directory.
			deps.clone()
		}
	};

	println!("cargo:rustc-link-search=native={}", link_dir.display());
	println!("cargo:rustc-link-search=native={}", deps.display());
	println!("cargo:rustc-link-search=native={}", profile_dir.display());

	// A cdylib-only path dependency does not reliably propagate `links`
	// metadata to this build script on Windows. The final engine artifacts
	// still have a stable package/hash/out layout, so add every engine OUT_DIR
	// explicitly. It is enough for these directories to exist now: Cargo may
	// write the DLL and import library only after this build script has run.
	let engine_build = profile_dir.join("build").join("oak-engine");
	if let Ok(entries) = std::fs::read_dir(engine_build) {
		for entry in entries.flatten() {
			let out = entry.path().join("out");
			if out.is_dir() {
				println!("cargo:rustc-link-search=native={}", out.display());
			}
		}
	}

	// MSVC needs the import library as well as the runtime DLL. With Cargo's
	// build-directory layout the two can be under an engine-specific nested
	// OUT_DIR rather than directly in deps, and the DLL may be found before
	// that import library exists in the directory being searched. Locate and
	// stage it independently instead of deriving its path from the DLL.
	if cfg!(target_os = "windows") {
		let import = artifact
			.as_ref()
			.and_then(|path| path.parent())
			.and_then(find_windows_import_library)
			.or_else(|| find_windows_import_library(&deps))
			.or_else(|| find_windows_import_library(&profile_dir.join("build")));
		if let Some(import) = import {
			let native = Path::new(&out_dir).join("native");
			if std::fs::create_dir_all(&native).is_ok() {
				let _ = std::fs::copy(&import, native.join("oak_engine.dll.lib"));
			}
			if let Some(parent) = import.parent() {
				println!("cargo:rustc-link-search=native={}", parent.display());
			}
			println!("cargo:rustc-link-search=native={}", native.display());
		}
	}

	// The engine cdylib is built with an @rpath/$ORIGIN install name so it is
	// relocatable. The SDK's own test binaries live in the same `deps`
	// directory; the staged copy is the fallback.
	if std::env::var("CARGO_CFG_TARGET_OS").as_deref() == Ok("macos") {
		println!("cargo:rustc-link-arg=-Wl,-rpath,@loader_path");
		println!("cargo:rustc-link-arg=-Wl,-rpath,{}", link_dir.display());
	} else if std::env::var("CARGO_CFG_TARGET_OS").as_deref() == Ok("linux") {
		println!("cargo:rustc-link-arg=-Wl,-rpath,$ORIGIN");
		println!("cargo:rustc-link-arg=-Wl,-rpath,{}", link_dir.display());
	}
}

fn artifact_extension() -> &'static str {
	if cfg!(target_os = "macos") {
		"dylib"
	} else if cfg!(target_os = "windows") {
		"dll"
	} else {
		"so"
	}
}

fn canonical_name() -> String {
	if cfg!(target_os = "windows") {
		"oak_engine.dll".to_string()
	} else {
		format!("liboak_engine.{}", artifact_extension())
	}
}

fn is_engine_file(name: &str) -> bool {
	let lower = name.to_ascii_lowercase();
	(lower.starts_with("liboak_engine") || lower.starts_with("oak_engine"))
		&& (lower.ends_with(".dylib") || lower.ends_with(".so") || lower.ends_with(".dll"))
}

fn find_windows_import_library(root: &Path) -> Option<PathBuf> {
	let canonical = root.join("oak_engine.dll.lib");
	if canonical.is_file() {
		return Some(canonical);
	}
	let mut stack = vec![(root.to_path_buf(), 0usize)];
	while let Some((dir, depth)) = stack.pop() {
		if let Ok(entries) = std::fs::read_dir(&dir) {
			for entry in entries.flatten() {
				let path = entry.path();
				let Ok(kind) = entry.file_type() else {
					continue;
				};
				if kind.is_file() {
					let is_import =
						path.file_name()
							.and_then(|name| name.to_str())
							.is_some_and(|name| {
								let lower = name.to_ascii_lowercase();
								(lower.starts_with("oak_engine") && lower.ends_with(".dll.lib"))
									|| lower == "oak_engine.lib"
							});
					if is_import {
						return Some(path);
					}
				} else if kind.is_dir() && depth < 4 {
					stack.push((path, depth + 1));
				}
			}
		}
	}
	None
}

fn find_engine_artifact(root: &Path) -> Option<PathBuf> {
	let canonical = root.join(canonical_name());
	if canonical.is_file() {
		return Some(canonical);
	}
	let mut stack = vec![(root.to_path_buf(), 0usize)];
	while let Some((dir, depth)) = stack.pop() {
		if let Ok(entries) = std::fs::read_dir(&dir) {
			for entry in entries.flatten() {
				let path = entry.path();
				let Ok(kind) = entry.file_type() else {
					continue;
				};
				if kind.is_file() {
					if path
						.file_name()
						.and_then(|name| name.to_str())
						.is_some_and(is_engine_file)
					{
						return Some(path);
					}
				} else if kind.is_dir() && depth < 4 {
					stack.push((path, depth + 1));
				}
			}
		}
	}
	None
}

fn publish_runtime_copy(source: &Path, dir: &Path) {
	if std::fs::create_dir_all(dir).is_err() {
		return;
	}
	let target = dir.join(canonical_name());
	if source == target {
		return;
	}
	let _ = std::fs::copy(source, &target);
	#[cfg(unix)]
	if let Ok(meta) = std::fs::metadata(source) {
		use std::os::unix::fs::PermissionsExt;
		let _ = std::fs::set_permissions(
			&target,
			std::fs::Permissions::from_mode(meta.permissions().mode()),
		);
	}
}

fn stage_engine_artifact(source: &Path, out_dir: &Path) -> PathBuf {
	let dir = out_dir.join("native");
	let target = dir.join(canonical_name());
	if std::fs::create_dir_all(&dir).is_err() {
		return source.parent().unwrap_or(out_dir).to_path_buf();
	}
	if std::fs::copy(source, &target).is_err() {
		return source.parent().unwrap_or(out_dir).to_path_buf();
	}
	#[cfg(unix)]
	if let Ok(meta) = std::fs::metadata(source) {
		use std::os::unix::fs::PermissionsExt;
		let _ = std::fs::set_permissions(
			&target,
			std::fs::Permissions::from_mode(meta.permissions().mode()),
		);
	}
	dir
}
