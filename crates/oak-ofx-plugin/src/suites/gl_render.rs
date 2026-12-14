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

//! OfxImageEffectOpenGLRenderSuiteV1（M11 第 2 期）：clipLoadTexture /
//! clipFreeTexture / flushResources。
//!
//! 语义对照 ofxGPURender.h（vendored，OpenGL Render Suite 一节）与
//! HostSupport 插件侧实现（HS: ofxhImageEffect.cpp:2296-2367）：
//!
//! - `clipLoadTexture(clip, time, format, region, *texture)`：把 clip
//!   在 `time` 的图像加载为 GL 纹理。纹理句柄是**属性集**（标签 0），
//!   含 ofxGPURender.h 规定的 12 个属性（OpenGLTextureIndex/
//!   OpenGLTextureTarget/PixelDepth/Components/PreMultiplication/
//!   RenderScale/PixelAspectRatio/Bounds/RegionOfDefinition/RowBytes/
//!   Field/UniqueIdentifier); the host keeps a strong reference
//!   ([`LIVE_TEXTURES`]) and clipFreeTexture removes it, releasing the
//!   texture (matching HS's get/release pairing).
//!   **OpenGLTextureIndex is the real GL texture name** (GL mode, see
//!   [`crate::gl_bridge`] scheme B): for the Output clip it is the GL
//!   texture the host created for the output frame (injected via GlCtx;
//!   the render driver creates it, attaches it to an FBO, reads it back
//!   and deletes it); for an input clip it is the GL texture obtained by
//!   uploading the image through the bridge during GL rendering (deleted
//!   by clipFreeTexture). 0 = CPU fallback (no GL name; the plugin falls
//!   back as the spec allows).
//! - Output clip: `format` is ignored and the host returns the handle of
//!   the already-attached output texture — binding the render target
//!   (ofxGPURender.h "the host must bind the resulting texture as the
//!   current color buffer") is part of the caller's contract: the GL
//!   render driver has already attached the output GL texture to an FBO
//!   and bound it before entering render_gl (equivalent to C++'s
//!   `PluginRenderer::attach_output_texture`). clipFreeTexture only
//!   releases the Output handle without deleting the texture (the host
//!   still has to read it back; the render driver deletes it afterwards).
//! - Input textures in GL mode are uploaded through
//!   [`crate::gl_bridge::create_input_texture`] (CPU frame → GL texture);
//!   in CPU mode (no GL context) the CPU texture from [`crate::render`] is
//!   kept. Texture format: under the end-to-end F32 constraint the pixel
//!   depth follows the clip negotiation result (always F32). The `format`
//!   argument uses kOfxBitDepth* names: NULL and Float are accepted; other
//!   standardized depths return kOfxStatErrUnsupported and unknown names
//!   return kOfxStatErrValue because this F32 pipeline cannot satisfy them.
//!   ofxGPURender.h notes that the host need not remap the
//!   image to the plugin's requested bit depth per Clip Preferences, so
//!   the plugin goes by the texture handle's PixelDepth/Components.
//! - `flushResources`: the host does not cache GPU resources between
//!   renders (textures are released immediately by clipFreeTexture) →
//!   nothing to release → kOfxStatReplyDefault
//!   (spec: "nothing the host could do").
//! - GL context rule (ofxGPURender.h "OpenGL Current Context"): the host
//!   only requires the context to be current during
//!   Render/BeginSequenceRender/EndSequenceRender/Attach/Detach; this
//!   implementation's convention is that the render driver acquires once
//!   for the whole GL render action ([`crate::gl_bridge::acquire`]), so the
//!   context is always current during this suite's callbacks, and the
//!   renderer handle is taken from [`crate::suites::gl_ctx`] TLS.

use std::collections::HashMap;
use std::ffi::{c_char, c_double, c_int, c_void, CStr, CString};
use std::panic::{catch_unwind, AssertUnwindSafe};
use std::sync::Mutex;

use crate::clip::ClipInstance;
use crate::image::Image;
use crate::property::{PropertySet, Value};
use crate::suites::{status, tag};

// ---- GL constants (ofxGPURender.h) ----

/// kOfxImageEffectPropOpenGLTextureIndex（ofxGPURender.h:135）。
pub(crate) const GL_TEXTURE_INDEX: &str = "OfxImageEffectPropOpenGLTextureIndex";
/// kOfxImageEffectPropOpenGLTextureTarget（ofxGPURender.h:152）。
pub(crate) const GL_TEXTURE_TARGET: &str = "OfxImageEffectPropOpenGLTextureTarget";

/// GLenum value of GL_TEXTURE_2D (0x0DE1; the OpenGLTextureTarget
/// property of a texture handle. A GL spec value, not an OFX macro).
pub(crate) const GL_TEXTURE_2D: i32 = 0x0DE1;

/// GL pixel-depth negotiation (ofxGPURender.h:65-89
/// kOfxOpenGLPropPixelDepth): the list of GL-render bit depths the plugin
/// descriptor declares as supported (optional).
///
/// 返回 Some(实际位深) 表示 GL 模式可行，None 表示管线无法满足
/// 插件声明 → 宿主应回退 CPU 渲染（ofxGPURender.h "the host will
/// try to provide buffers/textures in one of the supported formats"；
/// Phase 2 全链路 F32，无法提供其他位深）：
/// - 列表缺失/为空 → Some(Float)（宿主自选，规范默认）；
/// - 列表含 Float → Some(Float)；
/// - 列表存在且不含 Float → None（管线约束；GL 模式不可行）。
pub(crate) fn pick_gl_pixel_depth(
	plugin_props: &crate::property::PropertySet,
) -> Option<&'static str> {
	use crate::property::Value;
	let dim = plugin_props.dimension(crate::host::PROP_GL_PIXEL_DEPTH);
	if dim == 0 {
		return Some("OfxBitDepthFloat");
	}
	for i in 0..dim {
		if let Some(Value::String(s)) = plugin_props.get(crate::host::PROP_GL_PIXEL_DEPTH, i) {
			if s.to_string_lossy() == "OfxBitDepthFloat" {
				return Some("OfxBitDepthFloat");
			}
		}
	}
	None
}

// ---- 存活纹理表 -----------------------------------------------------------

/// 存活 GL 纹理表：clipLoadTexture 产出（props 地址 → 属性集 +
/// 纹理值 + 是否输出 clip + 真实 GL 纹理名[可选]）；clipFreeTexture
/// 摘除即释放——对应 HS 的 get/release 配对
/// （HS: ofxhImageEffect.cpp:2336-2351）。纹理是 oakrender 值（drop
/// 自动释放后端 token；原 `texture_free` 调用面随值模型删除）。
///
/// `gl_texture`：GL 模式下输入 clip 经 [`crate::gl_bridge`] 建的真实
/// GL 纹理名（输出 clip 恒 None——宿主自建并负责生命周期，见
/// [`crate::gl_bridge`] 模块文档）；摘除时经
/// [`delete_gl_texture_if_gl`] 删除。
///
/// 属性集必须**装箱**（Box 稳定堆地址）：纹理句柄指向它，函数返回后
/// 必须仍存活；栈上临时变量会悬垂（phase-2 实现初版的 bug）。
static LIVE_TEXTURES: std::sync::LazyLock<
	Mutex<HashMap<usize, (Box<PropertySet>, crate::render::Texture, bool, Option<i32>)>>,
> = std::sync::LazyLock::new(|| Mutex::new(HashMap::new()));

/// 登记纹理（clipLoadTexture 内部；`props` 装箱后取地址为句柄基址）。
/// `gl_texture`：真实 GL 纹理名（输入 clip GL 模式；无则 None）。
fn register(
	props: Box<PropertySet>,
	texture: crate::render::Texture,
	is_output: bool,
	gl_texture: Option<i32>,
) -> usize {
	let addr = &*props as *const PropertySet as usize;
	LIVE_TEXTURES
		.lock()
		.unwrap_or_else(|e| e.into_inner())
		.insert(addr, (props, texture, is_output, gl_texture));
	addr
}

/// 删除 GL 纹理（上下文 current 时；否则留给下次 GL 渲染前的兜底——
/// 正常路径 clipFreeTexture/purge 都在 GL render 期，上下文必 current）。
fn delete_gl_texture_if_gl(name: i32) {
	if crate::suites::gl_ctx().is_some() {
		crate::gl_bridge::delete_gl_texture(name);
	}
}

/// 释放全部残留输入纹理（GL render action 返回后的安全网：规范要求
/// 插件在 action 返回前 clipFreeTexture 全部句柄；遗漏的输入纹理在
/// 此释放，输出纹理保留——宿主还要读它）。GL 输入纹理同步删除
/// （上下文 current；render_gl 在清 GlCtx TLS 前调用本函数）。
pub(crate) fn purge_leftovers() {
	let mut live = LIVE_TEXTURES.lock().unwrap_or_else(|e| e.into_inner());
	let dropped: Vec<Option<i32>> = live
		.iter()
		.filter(|(_, (_, _, is_output, _))| !*is_output)
		.map(|(_, (_, _, _, gl))| *gl)
		.collect();
	live.retain(|_, (_, _, is_output, _)| *is_output);
	drop(live);
	for gl in dropped.into_iter().flatten() {
 			delete_gl_texture_if_gl(gl);
 		}
}

/// 公共入口模板：panic 兜底。
fn caught(f: impl FnOnce() -> Result<(), c_int>) -> c_int {
	catch_unwind(AssertUnwindSafe(f)).map_or_else(
		|_| status::FAILED,
		|r| r.map_or_else(|c| c, |()| status::OK),
	)
}

/// clip 句柄解析（实例期）。
fn resolve_clip(handle: *mut c_void) -> Result<&'static ClipInstance, c_int> {
	if handle.is_null() {
		return Err(status::ERR_BAD_HANDLE);
	}
	unsafe {
		match tag::kind(handle) {
			tag::CLIP => Ok(&*(tag::strip(handle) as *const ClipInstance)),
			_ => Err(status::ERR_BAD_HANDLE),
		}
	}
}

fn cs(s: &str) -> CString {
	CString::new(s).unwrap()
}

/// 把矩形写成 Int×4 属性（Bounds/ROD 用；OFX 图像属性是像素坐标）。
fn rect_props(props: &PropertySet, name: &str, rect: crate::instance::OfxRectD) {
	let b = |v: f64| Value::Int(v.round() as i32);
	props.define(name, vec![b(rect.x1), b(rect.y1), b(rect.x2), b(rect.y2)]);
}

/// 从 clip 属性读字符串（缺失返回默认）。
fn clip_string(clip: &ClipInstance, name: &str, default: &str) -> String {
	clip.props
		.get(name, 0)
		.map(|v| match v {
			Value::String(s) => s.to_string_lossy().into_owned(),
			_ => default.to_string(),
		})
		.unwrap_or_else(|| default.to_string())
}

/// 构造纹理属性集（ofxGPURender.h 规定的属性；输入与输出共用，
/// 只是数据来源不同）。`OpenGLTextureIndex` 为真实 GL 纹理名
/// （`texture_index`；0 = 无 GL 名——CPU 回退下插件按规范回退，纹理
/// 内容仍可经 clipGetImage 取用）。
#[allow(clippy::too_many_arguments)]
fn make_texture_props(
	width: f64,
	height: f64,
	components: crate::image::Components,
	depth: &str,
	premult: &str,
	par: f64,
	scale: crate::instance::RenderScale,
	row_bytes: i32,
	texture_index: i32,
) -> PropertySet {
	let props = PropertySet::new();
	props.set_one(GL_TEXTURE_INDEX, Value::Int(texture_index));
	props.set_one(GL_TEXTURE_TARGET, Value::Int(GL_TEXTURE_2D));
	props.set_one(
		crate::image::K_IMAGE_EFFECT_PROP_PIXEL_DEPTH,
		Value::String(cs(depth)),
	);
	props.set_one(
		crate::image::K_IMAGE_EFFECT_PROP_COMPONENTS,
		Value::String(cs(components.to_ofx())),
	);
	props.set_one(
		"OfxImageEffectPropPreMultiplication",
		Value::String(cs(premult)),
	);
	props.define(
		crate::host::PROP_RENDER_SCALE,
		vec![Value::Double(scale.x), Value::Double(scale.y)],
	);
	props.set_one("OfxImagePropPixelAspectRatio", Value::Double(par));
	let bounds = crate::instance::OfxRectD {
		x1: 0.0,
		y1: 0.0,
		x2: width,
		y2: height,
	};
	rect_props(&props, crate::image::K_IMAGE_PROP_BOUNDS, bounds);
	rect_props(&props, crate::image::K_IMAGE_PROP_ROD, bounds);
	props.set_one(crate::image::K_IMAGE_PROP_ROW_BYTES, Value::Int(row_bytes));
	props.set_one("OfxImagePropField", Value::String(cs("OfxFieldNone")));
	props.set_one(
		crate::image::K_IMAGE_PROP_UNIQUE_ID,
		Value::String(crate::image::unique_identifier()),
	);
	props
}

/// Validates the requested texture sample format against the F32 pipeline.
/// NULL lets the host choose Float; standardized but unsupported depths are
/// distinguished from names outside the OFX bit-depth contract.
fn validate_format(format: Option<&str>) -> Result<(), c_int> {
	match format {
		None | Some("OfxBitDepthFloat") => Ok(()),
		Some("OfxBitDepthNone")
		| Some("OfxBitDepthByte")
		| Some("OfxBitDepthShort")
		| Some("OfxBitDepthHalf") => Err(status::ERR_UNSUPPORTED),
		Some(_) => Err(status::ERR_VALUE),
	}
}

/// clipLoadTexture: loads the clip's image at `time` as a GL texture.
///
/// `format` is the requested texture bit depth (kOfxBitDepth*;
/// NULL = the host decides from the plugin's kOfxOpenGLPropPixelDepth —
/// phase 2 is end-to-end F32). `region` (spec coordinates, nullable) is
/// clipped to the clip's RoD — phase 2 supports only full frames (NULL); a
/// sub-region request returns Failed (the plugin continues per the spec,
/// treating it as black).
///
/// Parameters: `clip` is a clip handle registered in the instance phase
/// (`Output` takes a special branch); `time` is the requested time in
/// seconds on that clip's time base; `format` is a C string format name,
/// possibly NULL; `region` must currently be NULL; `out` receives the
/// property-set handle (`tag::PROPERTY_SET`, released by
/// [`clip_free_texture`]) and is written as NULL at call start.
///
/// The `Output` clip returns the already-attached output texture (`format`
/// is ignored; size comes from [`texture_size`]) with `OpenGLTextureIndex`
/// set to the real GL texture name created by the host (0 = CPU fallback).
/// Input clips prefer the zero-copy path on Linux/Windows: the render
/// driver has already imported the same GPU memory into GL, so the real
/// name is returned directly and download/upload is skipped (that entry
/// does not delete the GL texture on release; the driver cleans it up);
/// otherwise `fetch_image` fetches the image, uploads an RGBA32F GL texture
/// and creates a CPU texture; if the GL upload fails the texture index is
/// 0.
///
/// # Errors
///
/// `kOfxStatErrBadHandle`: `out` or `clip` is NULL, the handle is not CLIP,
/// or the Output texture size is non-positive.
/// `kOfxStatErrMissingHostFeature`: no GL context (not in GL rendering).
/// `kOfxStatFailed`: `region` is non-NULL, image fetch failed, the requested
/// format does not match the actual components (phase 2 does not convert),
/// or image size is non-positive.
/// `kOfxStatErrMemory`: CPU texture creation failed.
///
/// `format` 为请求的纹理格式（kOfxImageEffectGLFormat*；NULL = 宿主
/// 按插件的 kOfxOpenGLPropPixelDepth 决定——Phase 2 全链路 F32）。
/// `region`（规范坐标，可空）会裁剪到 clip 的 RoD——Phase 2 仅支持
/// 整帧（NULL）；子区域请求返回 Failed（插件按规范继续，视作黑底）。
unsafe extern "C" fn clip_load_texture(
	clip: *mut c_void,
	time: c_double,
	format: *const c_char,
	region: *const c_void,
	out: *mut *mut c_void,
) -> c_int {
	caught(|| {
		if out.is_null() {
			return Err(status::ERR_BAD_HANDLE);
		}
		unsafe { *out = std::ptr::null_mut() };
		let c = resolve_clip(clip)?;
		// GL 上下文（TLS）：仅 GL 渲染期存在（ofxGPURender.h 的
		// "OpenGL Current Context" 规则）。
		let gl = crate::suites::gl_ctx().ok_or(status::ERR_MISSING_HOST_FEATURE)?;

		let scale = crate::suites::render_ctx()
			.map(|ctx| ctx.scale)
			.unwrap_or(crate::instance::RenderScale { x: 1.0, y: 1.0 });

		if c.name == "Output" {
			// Output：返回已附着的输出纹理（format 忽略；渲染目标
			// 绑定由调用方契约保证——等价 C++ attach_output_texture）。
			let tex = gl.output_texture.clone();
			let (w, h) = texture_size(&tex);
			if w <= 0.0 || h <= 0.0 {
				return Err(status::ERR_BAD_HANDLE);
			}
			// OpenGLTextureIndex = 宿主为输出帧建的真实 GL 纹理名
			// （render 驱动 GL 分支经 GlCtx 注入；0 = CPU 回退）。
			let index = gl.output_gl_texture.unwrap_or(0);
			let props = make_texture_props(
				w,
				h,
				crate::image::Components::Rgba,
				gl.gl_pixel_depth,
				&clip_string(
					c,
					"OfxImageEffectPropPreMultiplication",
					crate::host::VALUE_PREMULTIPLIED,
				),
				clip_par(c),
				scale,
				(w as i32) * 4 * 4,
				index,
			);
			let addr = register(Box::new(props), tex, true, None);
			unsafe { *out = tag::make(addr as *const PropertySet, tag::PROPERTY_SET) };
			return Ok(());
		}

		let format = if format.is_null() {
			None
		} else {
			Some(
				unsafe { CStr::from_ptr(format) }
					.to_str()
					.map_err(|_| status::ERR_VALUE)?,
			)
		};
		validate_format(format)?;

		// Input clip: phase 2 only supports full frames (phase-1 constraint of fetch_image).
		if !region.is_null() {
			return Err(status::FAILED);
		}
		let image = c
			.fetch_image(time, scale, None)
			.map_err(|_| status::FAILED)?;
		let components = image.components();
		let premult = clip_string(
			c,
			"OfxImageEffectPropPreMultiplication",
			crate::host::VALUE_PREMULTIPLIED,
		);

		let (w, h) = (image_width(&image), image_height(&image));
		if w <= 0.0 || h <= 0.0 {
			return Err(status::FAILED);
		}
		// GL 模式：把输入图像上传成真实 GL 纹理（RGBA32F；上下文
		// current——render 驱动已 acquire），OpenGLTextureIndex 返回
		// 真实名；GL 上传失败 → 显式 Failed（插件按规范继续）。非 GL
		// 上下文（本函数仅在 GL 渲染期可达，此分支是 CPU 纹理兜底）：
		// 仍建 CPU 纹理、索引 0。
		let gl_tex = crate::gl_bridge::create_input_texture(
			w as i32,
			h as i32,
			image.pixels(),
		)
		.ok();
		let params = crate::render::VideoParams {
			width: w as i32,
			height: h as i32,
			format: crate::render::PIXEL_FORMAT_F32,
			..Default::default()
		};
		let tex = crate::render::texture_create(&params, image.pixels(), image.row_bytes() as i32)
			.map_err(|_| status::ERR_MEMORY)?;
		let props = make_texture_props(
			w,
			h,
			components,
			gl.gl_pixel_depth,
			&premult,
			clip_par(c),
			scale,
			image.row_bytes() as i32,
			gl_tex.unwrap_or(0),
		);
		let addr = register(Box::new(props), tex, false, gl_tex);
		unsafe { *out = tag::make(addr as *const PropertySet, tag::PROPERTY_SET) };
		Ok(())
	})
}

/// 纹理尺寸（经 [`crate::render::texture_get_params`]；失败回退 0,0）。
fn texture_size(tex: &crate::render::Texture) -> (f64, f64) {
	let p = crate::render::texture_get_params(tex);
	if p.width > 0 {
		(p.width as f64, p.height as f64)
	} else {
		(0.0, 0.0)
	}
}

fn image_width(image: &Image) -> f64 {
	(image.bounds().x2 - image.bounds().x1).round()
}

fn image_height(image: &Image) -> f64 {
	(image.bounds().y2 - image.bounds().y1).round()
}

/// clip 的协商像素比。
fn clip_par(c: &ClipInstance) -> f64 {
	c.props
		.get("OfxImagePropPixelAspectRatio", 0)
		.and_then(|v| match v {
			Value::Double(d) => Some(d),
			_ => None,
		})
		.unwrap_or(1.0)
}

/// clipFreeTexture：释放纹理（输入 clip 删除纹理值并释放真实 GL
/// 纹理；Output 只释放句柄不删纹理——宿主还要读它）。纹理是值：
/// 摘除表条目即 drop（原 `texture_free` 调用面随值模型删除）。
unsafe extern "C" fn clip_free_texture(texture_handle: *mut c_void) -> c_int {
	caught(|| {
		if texture_handle.is_null() {
			return Err(status::ERR_BAD_HANDLE);
		}
		let addr = tag::strip(texture_handle) as usize;
		let entry = {
			let mut live = LIVE_TEXTURES.lock().unwrap_or_else(|e| e.into_inner());
			live.remove(&addr)
		};
		match entry {
			Some((_props, _texture, _is_output, gl_tex)) => {
				// 输入 clip 的真实 GL 纹理随释放删除（上下文 current）。
				if let Some(gl) = gl_tex {
					delete_gl_texture_if_gl(gl);
				}
				Ok(())
			}
			None => Err(status::ERR_BAD_HANDLE),
		}
	})
}

/// flushResources：宿主不缓存 GPU 资源 → REPLY_DEFAULT（规范语义
/// "nothing the host could do"）。
unsafe extern "C" fn flush_resources() -> c_int {
	status::REPLY_DEFAULT
}

/// 函数表布局（与 SDK `OfxImageEffectOpenGLRenderSuiteV1` 逐字段
/// 一致；ofxGPURender.h:181-310）。
#[repr(C)]
pub struct GlRenderSuiteV1 {
	/// clipLoadTexture。
	pub clip_load_texture: unsafe extern "C" fn(
		*mut c_void,
		c_double,
		*const c_char,
		*const c_void,
		*mut *mut c_void,
	) -> c_int,
	/// clipFreeTexture。
	pub clip_free_texture: unsafe extern "C" fn(*mut c_void) -> c_int,
	/// flushResources。
	pub flush_resources: unsafe extern "C" fn() -> c_int,
}

/// 函数表实例。
pub fn suite_v1() -> &'static GlRenderSuiteV1 {
	static SUITE: std::sync::OnceLock<GlRenderSuiteV1> = std::sync::OnceLock::new();
	SUITE.get_or_init(|| GlRenderSuiteV1 {
		clip_load_texture,
		clip_free_texture,
		flush_resources,
	})
}

#[cfg(test)]
mod tests {
	use super::*;
	use crate::property::{PropertySet, Value};

	fn cs(s: &str) -> CString {
		CString::new(s).unwrap()
	}

	/// The GL render suite's live table is process-global state: every test in
	/// this module that touches it is serialized through this lock (otherwise
	/// purge_leftovers would step on other tests' registered entries).
	fn suite_lock() -> std::sync::MutexGuard<'static, ()> {
		static LOCK: std::sync::Mutex<()> = std::sync::Mutex::new(());
		LOCK.lock().unwrap_or_else(|e| e.into_inner())
	}

	fn clip(name: &str) -> ClipInstance {
		ClipInstance::from_descriptor(&crate::descriptor::ClipDescriptor::new(name))
	}

	fn clip_handle(c: &ClipInstance) -> *mut c_void {
		tag::make(&c.props as *const PropertySet, tag::CLIP)
	}

	fn f32_frame(w: i32, h: i32, fill: f32) -> crate::render::Frame {
		let params = crate::render::VideoParams {
			width: w,
			height: h,
			format: crate::render::PIXEL_FORMAT_F32,
			..Default::default()
		};
		let mut frame = crate::render::Frame::new();
		frame.set_video_params(params);
		assert!(frame.allocate());
		for c in frame.data.as_chunks_mut::<4>().0 {
			c.copy_from_slice(&fill.to_le_bytes());
		}
		frame
	}

	fn f32_texture(w: i32, h: i32, fill: f32) -> crate::render::Texture {
		crate::render::Texture::wrap_frame(f32_frame(w, h, fill))
	}

	struct FakeGpu;

	impl oak_core::backend::GpuContextLike for FakeGpu {
		fn kind(&self) -> oak_core::backend::BackendKind {
			oak_core::backend::BackendKind::Cpu
		}
		fn destroy_texture(&self, _token: u64) {}
		fn upload(
			&self,
			_token: u64,
			_frame: &oak_core::texture::Frame,
		) -> oak_render::error::Result<()> {
			Ok(())
		}
		fn download(&self, _token: u64) -> oak_render::error::Result<oak_core::texture::Frame> {
			Ok(oak_core::texture::Frame::new())
		}
		fn blit(
			&self,
			_src: u64,
			_dst: u64,
			_processor: Option<&oak_core::color::ColorProcessor>,
		) -> oak_render::error::Result<()> {
			Ok(())
		}
	}

	fn gl_ctx(output: crate::render::Texture, index: Option<i32>) -> crate::suites::GlCtx {
		crate::suites::GlCtx {
			renderer: std::sync::Arc::new(FakeGpu),
			output_texture: output,
			gl_pixel_depth: "OfxBitDepthFloat",
			output_gl_texture: index,
		}
	}

	/// Reads the property set from a handle written by clipLoadTexture.
	fn handle_props(handle: *mut c_void) -> PropertySet {
		assert_eq!(tag::kind(handle), tag::PROPERTY_SET, "texture handle tag 0");
		unsafe { (*(tag::strip(handle))).clone() }
	}

	// `Value` does not implement PartialEq (Pointer is not comparable) — assert by unwrapping per kind.

	fn prop_int(props: &PropertySet, name: &str, index: usize) -> i32 {
		match props.get(name, index) {
			Some(Value::Int(i)) => i,
			other => panic!("{name}[{index}] should be Int, got {other:?}"),
		}
	}

	fn prop_double(props: &PropertySet, name: &str, index: usize) -> f64 {
		match props.get(name, index) {
			Some(Value::Double(d)) => d,
			other => panic!("{name}[{index}] should be Double, got {other:?}"),
		}
	}

	fn prop_string(props: &PropertySet, name: &str, index: usize) -> String {
		match props.get(name, index) {
			Some(Value::String(s)) => s.to_string_lossy().into_owned(),
			other => panic!("{name}[{index}] should be String, got {other:?}"),
		}
	}

	/// GL pixel-depth negotiation matrix (ofxGPURender.h
	/// kOfxOpenGLPropPixelDepth): undeclared/contains Float → pipeline F32
	/// feasible; declared without Float → None (GL mode not feasible, fall back
	/// to CPU).
	#[test]
	fn pick_gl_pixel_depth_matrix() {
		let props = PropertySet::new();
		assert_eq!(pick_gl_pixel_depth(&props), Some("OfxBitDepthFloat"));

		let props2 = PropertySet::new();
		props2.define(
			crate::host::PROP_GL_PIXEL_DEPTH,
			vec![
				Value::String(cs("OfxBitDepthHalf")),
				Value::String(cs("OfxBitDepthByte")),
			],
		);
		assert_eq!(pick_gl_pixel_depth(&props2), None);

		let props3 = PropertySet::new();
		props3.define(
			crate::host::PROP_GL_PIXEL_DEPTH,
			vec![
				Value::String(cs("OfxBitDepthByte")),
				Value::String(cs("OfxBitDepthFloat")),
			],
		);
		assert_eq!(pick_gl_pixel_depth(&props3), Some("OfxBitDepthFloat"));

		let props4 = PropertySet::new();
		props4.define(
			crate::host::PROP_GL_PIXEL_DEPTH,
			vec![Value::String(cs("OfxBitDepthFloat"))],
		);
		assert_eq!(pick_gl_pixel_depth(&props4), Some("OfxBitDepthFloat"));

		// List present but its elements are not strings → skipped; no Float → None.
		let props5 = PropertySet::new();
		props5.define(crate::host::PROP_GL_PIXEL_DEPTH, vec![Value::Int(4)]);
		assert_eq!(pick_gl_pixel_depth(&props5), None);
	}

	/// Texture request formats follow the OFX bit-depth contract.
	#[test]
	fn format_validation_matrix() {
		assert_eq!(validate_format(None), Ok(()));
		assert_eq!(validate_format(Some("OfxBitDepthFloat")), Ok(()));
		for depth in [
			"OfxBitDepthNone",
			"OfxBitDepthByte",
			"OfxBitDepthShort",
			"OfxBitDepthHalf",
		] {
			assert_eq!(validate_format(Some(depth)), Err(status::ERR_UNSUPPORTED));
		}
		assert_eq!(validate_format(Some("bogus")), Err(status::ERR_VALUE));
		assert_eq!(
			validate_format(Some("OfxImageEffectGLFormatRGBA")),
			Err(status::ERR_VALUE)
		);
	}

	/// make_texture_props: all 12 properties prescribed by ofxGPURender.h are
	/// present and have the right values.
	#[test]
	fn make_texture_props_fields() {
		let props = make_texture_props(
			4.0,
			2.0,
			crate::image::Components::Rgb,
			"OfxBitDepthFloat",
			crate::host::VALUE_PREMULTIPLIED,
			1.5,
			crate::instance::RenderScale { x: 2.0, y: 3.0 },
			48,
			7,
		);
		assert_eq!(prop_int(&props, GL_TEXTURE_INDEX, 0), 7);
		assert_eq!(prop_int(&props, GL_TEXTURE_TARGET, 0), GL_TEXTURE_2D);
		assert_eq!(
			prop_string(&props, crate::image::K_IMAGE_EFFECT_PROP_PIXEL_DEPTH, 0),
			"OfxBitDepthFloat"
		);
		assert_eq!(
			prop_string(&props, crate::image::K_IMAGE_EFFECT_PROP_COMPONENTS, 0),
			"OfxImageComponentRGB"
		);
		assert_eq!(
			prop_string(&props, "OfxImageEffectPropPreMultiplication", 0),
			crate::host::VALUE_PREMULTIPLIED
		);
		assert_eq!(prop_double(&props, crate::host::PROP_RENDER_SCALE, 0), 2.0);
		assert_eq!(prop_double(&props, crate::host::PROP_RENDER_SCALE, 1), 3.0);
		assert_eq!(prop_double(&props, "OfxImagePropPixelAspectRatio", 0), 1.5);
		for (i, want) in [0, 0, 4, 2].iter().enumerate() {
			assert_eq!(
				prop_int(&props, crate::image::K_IMAGE_PROP_BOUNDS, i),
				*want,
				"Bounds[{i}]"
			);
			assert_eq!(
				prop_int(&props, crate::image::K_IMAGE_PROP_ROD, i),
				*want,
				"RoD[{i}]"
			);
		}
		assert_eq!(
			prop_int(&props, crate::image::K_IMAGE_PROP_ROW_BYTES, 0),
			48
		);
		assert_eq!(prop_string(&props, "OfxImagePropField", 0), "OfxFieldNone");
		assert!(matches!(
			props.get(crate::image::K_IMAGE_PROP_UNIQUE_ID, 0),
			Some(Value::String(_))
		));
	}

	/// rect_props: a Double rectangle rounds to Int×4 (negative half away from
	/// zero).
	#[test]
	fn rect_props_rounds_to_int() {
		let props = PropertySet::new();
		rect_props(
			&props,
			"r",
			crate::instance::OfxRectD {
				x1: 1.4,
				y1: -0.6,
				x2: 3.5,
				y2: 2.49,
			},
		);
		for (i, want) in [1, -1, 4, 2].iter().enumerate() {
			assert_eq!(prop_int(&props, "r", i), *want, "r[{i}]");
		}
	}

	/// clip_string / clip_par: string and non-string fallbacks, PAR defaults to
	/// 1.0 when missing.
	#[test]
	fn clip_string_and_par_fallbacks() {
		let c = clip("Source");
		assert_eq!(clip_string(&c, "missing", "def"), "def");
		assert_eq!(clip_par(&c), 1.0);

		c.props.set_one("s", Value::String(cs("xyz")));
		assert_eq!(clip_string(&c, "s", "def"), "xyz");
		c.props.set_one("s2", Value::Int(3));
		assert_eq!(clip_string(&c, "s2", "def"), "def");

		c.props
			.set_one("OfxImagePropPixelAspectRatio", Value::Double(2.0));
		assert_eq!(clip_par(&c), 2.0);
		c.props
			.set_one("OfxImagePropPixelAspectRatio", Value::Int(2));
		assert_eq!(clip_par(&c), 1.0, "non-Double falls back to 1.0");
	}

	/// texture_size / image_width / image_height.
	#[test]
	fn texture_size_and_image_dims() {
		assert_eq!(texture_size(&crate::render::Texture::dummy()), (0.0, 0.0));
		assert_eq!(texture_size(&f32_texture(3, 2, 0.0)), (3.0, 2.0));

		let img = Image::allocate(
			crate::image::BitDepth::Float,
			crate::image::Components::Rgba,
			crate::instance::OfxRectD {
				x1: 0.0,
				y1: 0.0,
				x2: 5.0,
				y2: 4.0,
			},
		);
		assert_eq!(image_width(&img), 5.0);
		assert_eq!(image_height(&img), 4.0);
	}

	/// resolve_clip: null handle / non-CLIP tag → BadHandle; a CLIP tag is
	/// valid.
	#[test]
	fn resolve_clip_handle_rules() {
		assert!(matches!(
			resolve_clip(std::ptr::null_mut()),
			Err(status::ERR_BAD_HANDLE)
		));
		let props = PropertySet::new();
		let wrong = tag::make(&props as *const PropertySet, tag::PROPERTY_SET);
		assert!(matches!(resolve_clip(wrong), Err(status::ERR_BAD_HANDLE)));
		let c = clip("Source");
		assert!(resolve_clip(clip_handle(&c)).is_ok());
	}

	/// clipLoadTexture: entry guards (null out / null clip / non-clip handle /
	/// no GL context).
	#[test]
	fn clip_load_texture_entry_guards() {
		let _lock = suite_lock();
		crate::suites::set_gl_ctx(None);
		let s = suite_v1();
		let c = clip("Source");
		let name = cs("OfxBitDepthFloat");
		let mut sentinel = 0u8;
		let mut out: *mut c_void = &mut sentinel as *mut u8 as *mut c_void;
		unsafe {
			// Null out → BadHandle (and it is not dereferenced).
			assert_eq!(
				(s.clip_load_texture)(
					clip_handle(&c),
					0.0,
					name.as_ptr(),
					std::ptr::null(),
					std::ptr::null_mut(),
				),
				status::ERR_BAD_HANDLE
			);
			// Null clip handle → BadHandle.
			assert_eq!(
				(s.clip_load_texture)(
					std::ptr::null_mut(),
					0.0,
					name.as_ptr(),
					std::ptr::null(),
					&mut out,
				),
				status::ERR_BAD_HANDLE
			);
			assert!(out.is_null(), "entry clears out first");
			// Non-clip tag → BadHandle.
			let wrong = tag::make(&c.props as *const PropertySet, tag::PROPERTY_SET);
			assert_eq!(
				(s.clip_load_texture)(wrong, 0.0, name.as_ptr(), std::ptr::null(), &mut out),
				status::ERR_BAD_HANDLE
			);
			// No GL context → MissingHostFeature (the GL suite is only reachable during GL rendering).
			assert_eq!(
				(s.clip_load_texture)(
					clip_handle(&c),
					0.0,
					name.as_ptr(),
					std::ptr::null(),
					&mut out,
				),
				status::ERR_MISSING_HOST_FEATURE
			);
		}
	}

	/// clipLoadTexture(Output): ignores format and returns the handle of the
	/// attached output texture (the real GL name is reported through
	/// OpenGLTextureIndex); free only removes the handle.
	#[test]
	fn clip_load_texture_output_clip() {
		let _lock = suite_lock();
		let s = suite_v1();
		let out_clip = clip("Output");
		let tex = f32_texture(4, 2, 0.25);
		crate::suites::set_gl_ctx(Some(gl_ctx(tex, Some(9))));
		let rgb = cs("OfxBitDepthByte"); // Output ignores the requested format.
		let mut handle: *mut c_void = std::ptr::null_mut();
		unsafe {
			assert_eq!(
				(s.clip_load_texture)(
					clip_handle(&out_clip),
					0.0,
					rgb.as_ptr(),
					std::ptr::null(),
					&mut handle,
				),
				status::OK
			);
		}
		let props = handle_props(handle);
		assert_eq!(prop_int(&props, GL_TEXTURE_INDEX, 0), 9);
		assert_eq!(prop_int(&props, GL_TEXTURE_TARGET, 0), GL_TEXTURE_2D);
		assert_eq!(
			prop_string(&props, crate::image::K_IMAGE_EFFECT_PROP_COMPONENTS, 0),
			"OfxImageComponentRGBA"
		);
		assert_eq!(prop_int(&props, crate::image::K_IMAGE_PROP_BOUNDS, 2), 4);
		// Row bytes = w × RGBA × F32; OpenGLTextureIndex=0 variant (CPU fallback).
		assert_eq!(
			prop_int(&props, crate::image::K_IMAGE_PROP_ROW_BYTES, 0),
			4 * 4 * 4
		);
		assert!(LIVE_TEXTURES
			.lock()
			.unwrap()
			.contains_key(&(tag::strip(handle) as usize)));

		// free: the output clip releases the handle only, not the texture (the host reads it back).
		unsafe {
			assert_eq!((s.clip_free_texture)(handle), status::OK);
			// Double release / null handle → BadHandle.
			assert_eq!((s.clip_free_texture)(handle), status::ERR_BAD_HANDLE);
			assert_eq!(
				(s.clip_free_texture)(std::ptr::null_mut()),
				status::ERR_BAD_HANDLE
			);
		}
		assert!(!LIVE_TEXTURES
			.lock()
			.unwrap()
			.contains_key(&(tag::strip(handle) as usize)));

		// output_gl_texture = None → index 0 (CPU fallback semantics).
		crate::suites::set_gl_ctx(Some(gl_ctx(f32_texture(2, 2, 0.0), None)));
		let mut h0: *mut c_void = std::ptr::null_mut();
		unsafe {
			assert_eq!(
				(s.clip_load_texture)(
					clip_handle(&out_clip),
					0.0,
					std::ptr::null(),
					std::ptr::null(),
					&mut h0,
				),
				status::OK
			);
		}
		assert_eq!(prop_int(&handle_props(h0), GL_TEXTURE_INDEX, 0), 0);
		unsafe {
			assert_eq!((s.clip_free_texture)(h0), status::OK);
		}
		crate::suites::set_gl_ctx(None);
	}

	/// clipLoadTexture(Output): attached texture is dummy/0-sized → BadHandle.
	#[test]
	fn clip_load_texture_output_rejects_empty_texture() {
		let _lock = suite_lock();
		let s = suite_v1();
		let out_clip = clip("Output");
		crate::suites::set_gl_ctx(Some(gl_ctx(crate::render::Texture::dummy(), None)));
		let mut handle: *mut c_void = std::ptr::null_mut();
		unsafe {
			assert_eq!(
				(s.clip_load_texture)(
					clip_handle(&out_clip),
					0.0,
					std::ptr::null(),
					std::ptr::null(),
					&mut handle,
				),
				status::ERR_BAD_HANDLE
			);
		}
		crate::suites::set_gl_ctx(None);
	}

	/// clipLoadTexture(input clip): full-frame restriction, format matching,
	/// negotiated properties and release; OpenGLTextureIndex=0 when GL is
	/// unavailable (CPU fallback).
	#[test]
	fn clip_load_texture_input_clip() {
		let _lock = suite_lock();
		// Real GL bridge on Linux/macOS: clipLoadTexture's GL upload requires the
		// context current (the production path guarantees it via render_driver's GlGuard).
		let _gl = crate::gl_bridge::acquire().ok();
		let s = suite_v1();
		let c = clip("Source");
		c.set_input_texture(Some(f32_texture(2, 2, 0.5)), 0.0);
		crate::suites::set_gl_ctx(Some(gl_ctx(crate::render::Texture::dummy(), None)));

		// Sub-region request (non-null region) → Failed (phase 2 is full-frame only).
		let region = crate::instance::OfxRectD::default();
		unsafe {
			let mut h: *mut c_void = std::ptr::null_mut();
			assert_eq!(
				(s.clip_load_texture)(
					clip_handle(&c),
					0.0,
					std::ptr::null(),
					&region as *const crate::instance::OfxRectD as *const c_void,
					&mut h,
				),
				status::FAILED
			);
		}

		// No input texture attached → Failed (fetch_image NotFound mapped).
		let empty = clip("Source");
		unsafe {
			let mut h: *mut c_void = std::ptr::null_mut();
			assert_eq!(
				(s.clip_load_texture)(
					clip_handle(&empty),
					0.0,
					std::ptr::null(),
					std::ptr::null(),
					&mut h,
				),
				status::FAILED
			);
		}

		// The F32 pipeline cannot satisfy an 8-bit request.
		let byte = cs("OfxBitDepthByte");
		unsafe {
			let mut h: *mut c_void = std::ptr::null_mut();
			assert_eq!(
				(s.clip_load_texture)(
					clip_handle(&c),
					0.0,
					byte.as_ptr(),
					std::ptr::null(),
					&mut h,
				),
				status::ERR_UNSUPPORTED
			);
		}

		// Success (format=NULL): the texture-handle properties are complete.
		let mut handle: *mut c_void = std::ptr::null_mut();
		unsafe {
			assert_eq!(
				(s.clip_load_texture)(
					clip_handle(&c),
					0.0,
					std::ptr::null(),
					std::ptr::null(),
					&mut handle,
				),
				status::OK
			);
		}
		let props = handle_props(handle);
		assert_eq!(
			prop_string(&props, crate::image::K_IMAGE_EFFECT_PROP_COMPONENTS, 0),
			"OfxImageComponentRGBA"
		);
		assert_eq!(
			prop_string(&props, crate::image::K_IMAGE_EFFECT_PROP_PIXEL_DEPTH, 0),
			"OfxBitDepthFloat"
		);
		assert_eq!(
			prop_int(&props, crate::image::K_IMAGE_PROP_ROW_BYTES, 0),
			2 * 4 * 4
		);
		assert_eq!(prop_int(&props, GL_TEXTURE_TARGET, 0), GL_TEXTURE_2D);
		// Not GL (Linux/Windows stub) → index 0; on macOS with GL it is > 0.
		let index = match props.get(GL_TEXTURE_INDEX, 0) {
			Some(Value::Int(i)) => i,
			other => panic!("OpenGLTextureIndex should be Int, got {other:?}"),
		};
		if crate::gl_bridge::gl_available() {
			assert!(
				index > 0,
				"input texture should have a real GL name when GL is available"
			);
		} else {
			assert_eq!(index, 0, "index is 0 without GL");
		}

		// Explicit Float succeeds; other standardized depths and unknown names fail.
		let float = cs("OfxBitDepthFloat");
		let half = cs("OfxBitDepthHalf");
		let bogus = cs("bogus");
		let mut h2: *mut c_void = std::ptr::null_mut();
		let mut h3: *mut c_void = std::ptr::null_mut();
		let mut h4: *mut c_void = std::ptr::null_mut();
		unsafe {
			assert_eq!(
				(s.clip_load_texture)(
					clip_handle(&c),
					0.0,
					float.as_ptr(),
					std::ptr::null(),
					&mut h2
				),
				status::OK
			);
			assert_eq!(
				(s.clip_load_texture)(
					clip_handle(&c),
					0.0,
					half.as_ptr(),
					std::ptr::null(),
					&mut h3
				),
				status::ERR_UNSUPPORTED
			);
			assert_eq!(
				(s.clip_load_texture)(
					clip_handle(&c),
					0.0,
					bogus.as_ptr(),
					std::ptr::null(),
					&mut h4
				),
				status::ERR_VALUE
			);
			// A non-UTF-8 format string is invalid.
			let bad = CString::new(vec![0xFFu8]).unwrap();
			let mut h5: *mut c_void = std::ptr::null_mut();
			assert_eq!(
				(s.clip_load_texture)(
					clip_handle(&c),
					0.0,
					bad.as_ptr(),
					std::ptr::null(),
					&mut h5,
				),
				status::ERR_VALUE
			);
			// free input texture: drops the table entry (GL mode also deletes the real GL texture).
			assert_eq!((s.clip_free_texture)(h2), status::OK);
			assert_eq!((s.clip_free_texture)(handle), status::OK);
		}
		crate::suites::set_gl_ctx(None);
	}

	/// clipLoadTexture: the render context's scale flows into the texture
	/// properties; a 0-sized image → Failed.
	#[test]
	fn clip_load_texture_uses_render_scale_and_rejects_zero_image() {
		let _lock = suite_lock();
		let s = suite_v1();

		// With a render ctx: scale is written into the handle's RenderScale property.
		let c = clip("Source");
		c.set_input_texture(Some(f32_texture(2, 2, 0.0)), 0.0);
		crate::suites::set_render_ctx(Some(crate::suites::RenderCtx {
			time: 1.0,
			scale: crate::instance::RenderScale { x: 2.0, y: 2.0 },
			range: crate::instance::OfxRangeD { min: 0.0, max: 1.0 },
		}));
		crate::suites::set_gl_ctx(Some(gl_ctx(crate::render::Texture::dummy(), None)));
		let mut handle: *mut c_void = std::ptr::null_mut();
		unsafe {
			assert_eq!(
				(s.clip_load_texture)(
					clip_handle(&c),
					0.0,
					std::ptr::null(),
					std::ptr::null(),
					&mut handle,
				),
				status::OK
			);
		}
		let props = handle_props(handle);
		assert_eq!(prop_double(&props, crate::host::PROP_RENDER_SCALE, 0), 2.0);
		unsafe {
			assert_eq!((s.clip_free_texture)(handle), status::OK);
		}
		crate::suites::set_render_ctx(None);

		// 0×0 frame (not dummy: data is non-empty) → image_width == 0 → Failed.
		let zero = clip("Source");
		let params = crate::render::VideoParams {
			format: crate::render::PIXEL_FORMAT_F32,
			..Default::default()
		};
		let mut frame = crate::render::Frame::new();
		frame.set_video_params(params);
		frame.data = vec![0u8; 16];
		zero.set_input_texture(Some(crate::render::Texture::wrap_frame(frame)), 0.0);
		let mut h: *mut c_void = std::ptr::null_mut();
		unsafe {
			assert_eq!(
				(s.clip_load_texture)(
					clip_handle(&zero),
					0.0,
					std::ptr::null(),
					std::ptr::null(),
					&mut h,
				),
				status::FAILED
			);
		}
		crate::suites::set_gl_ctx(None);
	}

	/// purge_leftovers: releases leftover input handles and keeps the output
	/// handle (the host still has to read it back).
	#[test]
	fn purge_leftovers_keeps_outputs() {
		let _lock = suite_lock();
		let s = suite_v1();
		let input = clip("Source");
		input.set_input_texture(Some(f32_texture(2, 2, 0.0)), 0.0);
		let out_clip = clip("Output");
		crate::suites::set_gl_ctx(Some(gl_ctx(f32_texture(2, 2, 0.0), Some(1))));
		let mut input_handle: *mut c_void = std::ptr::null_mut();
		let mut out_handle: *mut c_void = std::ptr::null_mut();
		unsafe {
			assert_eq!(
				(s.clip_load_texture)(
					clip_handle(&input),
					0.0,
					std::ptr::null(),
					std::ptr::null(),
					&mut input_handle,
				),
				status::OK
			);
			assert_eq!(
				(s.clip_load_texture)(
					clip_handle(&out_clip),
					0.0,
					std::ptr::null(),
					std::ptr::null(),
					&mut out_handle,
				),
				status::OK
			);
		}
		assert!(LIVE_TEXTURES
			.lock()
			.unwrap()
			.contains_key(&(tag::strip(input_handle) as usize)));
		assert!(LIVE_TEXTURES
			.lock()
			.unwrap()
			.contains_key(&(tag::strip(out_handle) as usize)));

		purge_leftovers();
		let live = LIVE_TEXTURES.lock().unwrap();
		assert!(
			!live.contains_key(&(tag::strip(input_handle) as usize)),
			"input handle should be released by cleanup"
		);
		assert!(
			live.contains_key(&(tag::strip(out_handle) as usize)),
			"output handle should be kept"
		);
		drop(live);
		unsafe {
			assert_eq!((s.clip_free_texture)(out_handle), status::OK);
		}
		crate::suites::set_gl_ctx(None);
	}

	/// delete_gl_texture_if_gl: no-op without a GL context; with a context it
	/// deletes through the bridge (the bridge is a stub when GL is unavailable,
	/// so this only verifies it does not panic).
	#[test]
	fn delete_gl_texture_if_gl_branches() {
		let _lock = suite_lock();
		crate::suites::set_gl_ctx(None);
		delete_gl_texture_if_gl(3);
		crate::suites::set_gl_ctx(Some(gl_ctx(crate::render::Texture::dummy(), None)));
		delete_gl_texture_if_gl(4);
		crate::suites::set_gl_ctx(None);
	}

	/// flushResources: the host caches no GPU resources → ReplyDefault.
	#[test]
	fn flush_resources_replies_default() {
		unsafe {
			assert_eq!((suite_v1().flush_resources)(), status::REPLY_DEFAULT);
		}
	}
}
