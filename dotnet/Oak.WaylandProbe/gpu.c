// Standalone Vulkan presentation probe, invoked only on Avalonia's Wayland worker.
#define _POSIX_C_SOURCE 200809L
#define VK_USE_PLATFORM_WAYLAND_KHR
#include <libplacebo/vulkan.h>
#include <libplacebo/renderer.h>
#include <stdio.h>
#include <stdlib.h>
#include "feedback.h"
#include "timings.h"
#include "half.h"
#include "vk-preview.h"

struct imported_frame {
    VkImage image;
    VkDeviceMemory memory;
    pl_tex tex;
    uint64_t tag;
};

// The VkImage is borrowed by libplacebo. Do not release its backing
// allocation until all submissions sampling this image are complete.
static void retire(pl_vulkan vk, struct imported_frame *f) {
    if (!f->tex) return;
    if (pl_tex_poll(vk->gpu, f->tex, 0)) pl_gpu_finish(vk->gpu);
    pl_tex_destroy(vk->gpu, &f->tex);
    vkDestroyImage(vk->device, f->image, NULL);
    vkFreeMemory(vk->device, f->memory, NULL);
    *f = (struct imported_frame){0};
}

enum { capacity = 12 };
struct gpu_plane {
    struct feedback feedback;
    pl_log log;
    pl_vk_inst instance;
    VkSurfaceKHR surface;
    pl_vulkan vk;
    pl_swapchain swap;
    pl_renderer renderer;
    pl_tex frames[capacity];
    pl_buf staging[3];
    struct histogram transfer, acquire, render, submit, shader;
    struct imported_frame imports[3];
    unsigned imported;
    unsigned next_slot;
    bool half, srgb, editor, prefer_sdr;
    int output;
    int output_depth;
    int logged;
};

// All surfaces on one Wayland worker use one Vulkan device. Tearing down
// a loader instance while a sibling swapchain is live can invalidate WSI
// entry points in the driver. Keep it alive through the last child.
static _Thread_local struct {
    pl_log log;
    pl_vk_inst instance;
    pl_vulkan vk;
    unsigned users;
} shared;

unsigned gpu_close(struct gpu_plane *p) {
    if (!p) return 0;
    unsigned count = feedback_close(&p->feedback);
    if (p->vk) {
        pl_gpu_finish(p->vk->gpu);
        for (int i=0;i<3;i++) retire(p->vk, &p->imports[i]);
        if (p->imported) fprintf(stderr,"vulkan_imported=%u\n",p->imported);
        for (int i = 0; i < 3; i++) pl_buf_destroy(p->vk->gpu, &p->staging[i]);
        pl_renderer_destroy(&p->renderer);
        for (int i = 0; i < capacity; i++) pl_tex_destroy(p->vk->gpu, &p->frames[i]);
        pl_swapchain_destroy(&p->swap);
    }
    if (p->surface) vkDestroySurfaceKHR(p->instance->instance, p->surface, NULL);
    if (--shared.users == 0) {
        pl_vulkan_destroy(&shared.vk);
        pl_vk_inst_destroy(&shared.instance);
        pl_log_destroy(&shared.log);
    }
    report("upload_cpu", &p->transfer);
    report("acquire_cpu", &p->acquire);
    report("render_cpu", &p->render);
    report("submit_cpu", &p->submit);
    report("last_shader_gpu", &p->shader);
    free(p);
    return count;
}

static struct gpu_plane *open_plane(struct wl_display *display, struct wl_surface *surface,
                                    bool editor, bool prefer_sdr) {
    struct gpu_plane *p = calloc(1, sizeof *p);
    if (!p) return NULL;
    p->editor = editor;
    p->prefer_sdr = prefer_sdr;
    shared.users++;
    if (!feedback_init(&p->feedback, display, surface)) goto fail;
    if (!shared.log) shared.log = pl_log_create(PL_API_VER, pl_log_params(.log_cb = pl_log_simple, .log_level = PL_LOG_WARN));
    const char *ext[] = {VK_KHR_SURFACE_EXTENSION_NAME, VK_KHR_WAYLAND_SURFACE_EXTENSION_NAME,
                         VK_EXT_SWAPCHAIN_COLOR_SPACE_EXTENSION_NAME};
    p->log = shared.log;
    if (!shared.instance) shared.instance = pl_vk_inst_create(p->log, pl_vk_inst_params(.extensions = ext, .num_extensions = 2,
        .opt_extensions = ext + 2, .num_opt_extensions = 1));
    p->instance = shared.instance;
    if (!p->instance) goto fail;
    VkWaylandSurfaceCreateInfoKHR info = {.sType = VK_STRUCTURE_TYPE_WAYLAND_SURFACE_CREATE_INFO_KHR,
                                         .display = display, .surface = surface};
    if (vkCreateWaylandSurfaceKHR(p->instance->instance, &info, NULL, &p->surface) != VK_SUCCESS) goto fail;
    if (!shared.vk) {
        const char *external = VK_KHR_EXTERNAL_MEMORY_FD_EXTENSION_NAME;
        struct pl_vulkan_params opts = pl_vulkan_default_params;
        opts.instance = p->instance->instance;
        opts.surface = p->surface;
        opts.opt_extensions = &external;
        opts.num_opt_extensions = 1;
        const char *share = getenv("OAK_VK_PREVIEW");
        if (editor && (!share || strcmp(share, "0")))
            opts.async_transfer = opts.async_compute = false;
        shared.vk = pl_vulkan_create(p->log, &opts);
    }
    p->vk = shared.vk;
    if (!p->vk) goto fail;
    VkPhysicalDeviceProperties props;
    vkGetPhysicalDeviceProperties(p->vk->phys_device, &props);
    fprintf(stderr, "GPU %s\n", props.deviceName);
    if (props.deviceType == VK_PHYSICAL_DEVICE_TYPE_CPU) goto fail;
    p->half = can_pack_half();
    if (p->half && !verify_half()) goto fail;
    fprintf(stderr, "transfer_bits=%d\n", p->half ? 16 : 32);
    p->renderer = pl_renderer_create(p->log, p->vk->gpu);
    struct pl_vulkan_swapchain_params swapchain = {
        .surface = p->surface, .present_mode = VK_PRESENT_MODE_FIFO_KHR,
        .disable_10bit_sdr = prefer_sdr,
    };
#if PL_API_VER >= 359
    swapchain.color_bits = prefer_sdr ? 8 : 10;
#endif
    p->swap = pl_vulkan_create_swapchain(p->vk, &swapchain);
    if (!p->renderer || !p->swap) goto fail;
    p->srgb = editor;
    pl_swapchain_colorspace_hint(p->swap, (editor || prefer_sdr) ? &pl_color_space_srgb : &pl_color_space_hdr10);
    return p;
fail:
    gpu_close(p);
    return NULL;
}

// The measurement probe must never count an SDR frame as HDR10.
struct gpu_plane *gpu_open(struct wl_display *display, struct wl_surface *surface) {
    return open_plane(display, surface, false, false);
}

struct gpu_plane *gpu_open_preview(struct wl_display *display, struct wl_surface *surface, int sdr) {
    return open_plane(display, surface, true, sdr != 0);
}

static int output_mode(bool editor, bool prefer_sdr, int depth, struct pl_color_space color) {
    if (!prefer_sdr && depth >= 10 && color.transfer == PL_COLOR_TRC_PQ &&
        color.primaries == PL_COLOR_PRIM_BT_2020) return 10;
    if (editor && depth >= 8 &&
        (color.transfer == PL_COLOR_TRC_SRGB || color.transfer == PL_COLOR_TRC_UNKNOWN) &&
        (color.primaries == PL_COLOR_PRIM_BT_709 || color.primaries == PL_COLOR_PRIM_UNKNOWN)) return 8;
    return 0;
}

int gpu_output_depth(const struct gpu_plane *p) {
    return p->output_depth;
}

int gpu_output_mode(const struct gpu_plane *p) {
    return p->output;
}

static int draw(struct gpu_plane *p, int index, const float *data, int stride, int width, int height) {
    bool imported = index == -4;
    if (imported) index = 0;
    bool stream = index < 0;
    if (index < -3 || index >= capacity || width <= 0 || height <= 0 || stride < width * 16) return -1;
    if (stream) index = -1 - index;
    pl_gpu gpu = p->vk->gpu;
    uint64_t start = timestamp();
    if (stream && p->frames[index] && (p->frames[index]->params.w != width ||
        p->frames[index]->params.h != height))
        pl_tex_destroy(gpu, &p->frames[index]);
    bool upload = !imported && (stream || !p->frames[index]);
    if (!imported && !p->frames[index]) {
        int bits = p->half ? 16 : 32;
        pl_fmt format = pl_find_fmt(gpu, PL_FMT_FLOAT, 4, bits, bits, PL_FMT_CAP_SAMPLEABLE);
        if (!format) return -2;
        p->frames[index] = pl_tex_create(gpu, pl_tex_params(.w = width, .h = height, .format = format,
                                                            .sampleable = true, .host_writable = true));
        if (!p->frames[index]) return -3;
    }
    if (upload) {
        size_t pitch = p->half ? (size_t)width * 8 : (size_t)stride;
        size_t bytes = pitch * height;
        // Tick jumps and repeated layout draws must not reuse an in-flight DMA buffer.
        unsigned slot = p->next_slot;
        uint64_t deadline = timestamp() + 100000000;
        while (p->staging[slot] && pl_buf_poll(gpu, p->staging[slot], 0)) {
            slot = (slot + 1) % 3;
            if (slot == p->next_slot) {
                if (timestamp() >= deadline) return -8;
                if (!pl_buf_poll(gpu, p->staging[slot], 1000000)) break;
            }
        }
        p->next_slot = (slot + 1) % 3;
        if (p->staging[slot] && p->staging[slot]->params.size != bytes)
            pl_buf_destroy(gpu, &p->staging[slot]);
        if (!p->staging[slot])
            p->staging[slot] = pl_buf_create(gpu, pl_buf_params(.size = bytes,
                .host_writable = true, .host_mapped = true, .memory_type = PL_BUF_MEM_HOST));
        pl_buf buf = p->staging[slot];
        if (!buf || buf->params.size != bytes) return -3;
        if (p->half) {
            pack_half_frame(data, stride / sizeof(float), buf->data, (size_t)width * 4, height);
        } else {
            pl_buf_write(gpu, buf, 0, data, bytes);
        }
        if (!pl_tex_upload(gpu, pl_tex_transfer_params(
                .tex = p->frames[index], .row_pitch = pitch, .buf = buf))) return -3;
    }
    uint64_t uploaded = timestamp();
    int w = width, h = height;
    if (!pl_swapchain_resize(p->swap, &w, &h) || w != width || h != height) return -4;
    struct pl_swapchain_frame target;
    if (!pl_swapchain_start_frame(p->swap, &target)) return -5;
    uint64_t acquired = timestamp();
    int depth = target.fbo->params.format->component_depth[0];
    if (!p->logged++) fprintf(stderr, "Vulkan %dx%d %s depth=%d pq=%d\n", w, h,
        target.fbo->params.format->name, depth, target.color_space.transfer == PL_COLOR_TRC_PQ);
    struct pl_frame src = {
        .num_planes = 1,
        .planes = {{.texture = imported ? p->imports[(p->imported-1)%3].tex : p->frames[index], .components = 4, .component_mapping = {0, 1, 2, 3}}},
        .repr = pl_color_repr_rgb, .color = p->srgb ? pl_color_space_srgb : pl_color_space_hdr10
    };
    struct pl_frame dst;
    pl_frame_from_swapchain(&dst, &target);
    struct pl_render_params params = pl_render_fast_params;
    params.info_callback = shader_time;
    params.info_priv = &p->shader;
    int mode = output_mode(p->editor, p->prefer_sdr || p->srgb, depth, target.color_space);
    if (mode == 8) {
        // Unspecified Wayland surfaces default to sRGB. Map PQ source pixels
        // to this destination once, without altering project or scope data.
        dst.color = pl_color_space_srgb;
        params.color_map_params = &pl_color_map_default_params;
    }
    bool ok = mode && pl_render_image(p->renderer, &src, &dst, &params);
    // Every acquired frame must be submitted, even on an unsupported
    // output or renderer error. Never expose uninitialized swapchain data.
    if (!ok) pl_frame_clear(gpu, &dst, (float[3]){0});
    uint64_t rendered = timestamp();
    ok = ok && feedback_request(&p->feedback);
    if (!pl_swapchain_submit_frame(p->swap)) return -6;
    pl_swapchain_swap_buffers(p->swap);
    if (p->logged > 60) {
        if (upload) record(&p->transfer, uploaded - start);
        record(&p->acquire, acquired - uploaded);
        record(&p->render, rendered - acquired);
        record(&p->submit, timestamp() - rendered);
    }
    if (ok) { p->output = mode; p->output_depth = depth; }
    return ok ? 0 : -7;
}

// A broken display is recovered by the backend's disconnect/replay cycle.
// Do not turn a WSI error on the old connection into a permanent UI failure.
static int submit_draw(struct gpu_plane *p, int index, const float *data, int stride, int width, int height) {
    int result = draw(p, index, data, stride, width, height);
    if (result && wl_display_get_error(p->feedback.display)) return 1;
    return result;
}


int gpu_draw(struct gpu_plane *p, int index, const float *data, int stride, int width, int height) {
    if (index < -3) return -1;
    return submit_draw(p, index, data, stride, width, height);
}

// The editor supplies one complete, bounded 16:9 RGBA raster.
// Change the surface hint before acquiring a frame at an SDR/HDR cut.
static int preview(struct gpu_plane *p, const float *data, int width, int height, int pq, uint64_t tag,
                   int fd, const uint64_t *info) {
    if (!p || (!data && !info) || width < 1 || height < 1 || width > 7680 || height > 7680) return -1;
    // Never start a frame that cannot be tracked. A slow compositor can
    // tie up every feedback slot while the parent is still being mapped.
    struct feedback *f = &p->feedback;
    if (feedback_full(f)) {
        if (wl_display_dispatch_queue_pending(f->display, f->queue) < 0) return 1;
        if (feedback_full(f)) return 2;
    }
    if (info && (!p->imported || p->imports[(p->imported-1)%3].tag != tag)) {
        if (!vkGetDeviceProcAddr(p->vk->device, "vkGetMemoryFdKHR")) return -9;
        struct imported_frame *slot = &p->imports[p->imported%3];
        retire(p->vk, slot);
        slot->tex = preview_import(p->vk, fd, width, height, info[5], info[4],
                                   (const uint8_t *)info, &slot->image, &slot->memory);
        if (!slot->tex) return -9;
        slot->tag = tag;
        p->imported++;
    }
    if (!p->prefer_sdr && p->srgb != !pq)
        pl_swapchain_colorspace_hint(p->swap, pq ? &pl_color_space_hdr10 : &pl_color_space_srgb);
    p->srgb = !pq;
    p->feedback.tag = tag;
    return submit_draw(p, info ? -4 : -1, data, width * 16, width, height);
}

int gpu_preview(struct gpu_plane *p, const float *data, int width, int height, int pq, uint64_t tag) {
    return preview(p,data,width,height,pq,tag,-1,NULL);
}

int gpu_preview_fd(struct gpu_plane *p, int fd, const uint64_t *info, int width, int height, int pq, uint64_t tag) {
    if (fd < 0 || !info) return -9;
    return preview(p,NULL,width,height,pq,tag,fd,info);
}

uint64_t gpu_frame_count(const struct gpu_plane *p) {
    return p->feedback.unique_frames;
}

uint64_t gpu_presented(const struct gpu_plane *p) {
    return p->feedback.last_presented_tag;
}
