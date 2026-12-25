// Test-only wl_shm presenter. Each renderer owns its queue, proxies and
// immutable XR30 buffer. The display and child surface belong to Avalonia.
#define _GNU_SOURCE
#include <stdint.h>
#include <stdlib.h>
#include <string.h>
#include <sys/mman.h>
#include <unistd.h>
#include "presentation-time.h"
#include "color-management-v1.h"

struct plane {
    struct wl_display *display;
    struct wl_surface *surface;
    struct wl_event_queue *queue;
    struct wl_registry *registry;
    struct wl_shm *shm;
    struct wp_presentation *presentation;
    struct wp_color_manager_v1 *manager;
    struct wp_color_management_surface_v1 *color;
    struct wp_image_description_v1 *description;
    struct wp_presentation_feedback *feedback;
    struct wl_buffer *buffer;
    uint32_t primaries, transfer;
    int xr30, parametric, intent, gamut, tf, ready, presented;
};

static void global(void *data, struct wl_registry *registry, uint32_t id,
                   const char *name, uint32_t version) {
    struct plane *p = data;
#define BIND(type, field) \
    if (!p->field && !strcmp(name, type##_interface.name)) \
        p->field = wl_registry_bind(registry, id, &type##_interface, 1)
    BIND(wl_shm, shm);
    BIND(wp_presentation, presentation);
    BIND(wp_color_manager_v1, manager);
#undef BIND
}
static void removed(void *data, struct wl_registry *r, uint32_t id) {}
static void format(void *data, struct wl_shm *s, uint32_t value) {
    ((struct plane *)data)->xr30 |= value == WL_SHM_FORMAT_XRGB2101010;
}
static void clock_id(void *data, struct wp_presentation *p, uint32_t id) {}
static void intent(void *data, struct wp_color_manager_v1 *m, uint32_t v) {
    ((struct plane *)data)->intent |= v == WP_COLOR_MANAGER_V1_RENDER_INTENT_PERCEPTUAL;
}
static void feature(void *data, struct wp_color_manager_v1 *m, uint32_t v) {
    ((struct plane *)data)->parametric |= v == WP_COLOR_MANAGER_V1_FEATURE_PARAMETRIC;
}
static void tf(void *data, struct wp_color_manager_v1 *m, uint32_t v) {
    struct plane *p = data;
    p->tf |= v == p->transfer;
}
static void gamut(void *data, struct wp_color_manager_v1 *m, uint32_t v) {
    struct plane *p = data;
    p->gamut |= v == p->primaries;
}
static void done(void *data, struct wp_color_manager_v1 *m) {}
static void failed(void *data, struct wp_image_description_v1 *d, uint32_t cause, const char *msg) {
    ((struct plane *)data)->ready = -1;
}
static void accepted(void *data, struct wp_image_description_v1 *d, uint32_t id) {
    ((struct plane *)data)->ready = 1;
}
static void output(void *data, struct wp_presentation_feedback *f, struct wl_output *o) {}
static void discarded(void *data, struct wp_presentation_feedback *f) {
    ((struct plane *)data)->feedback = NULL;
    wp_presentation_feedback_destroy(f);
}
static void presented(void *data, struct wp_presentation_feedback *f, uint32_t hi, uint32_t lo,
                      uint32_t ns, uint32_t refresh, uint32_t seq_hi, uint32_t seq_lo, uint32_t flags) {
    ((struct plane *)data)->presented++;
    discarded(data, f);
}
static const struct wl_registry_listener registry_listener = {global, removed};
static const struct wl_shm_listener shm_listener = {format};
static const struct wp_presentation_listener presentation_listener = {clock_id};
static const struct wp_color_manager_v1_listener manager_listener = {
    .supported_intent = intent, .supported_feature = feature, .supported_tf_named = tf,
    .supported_primaries_named = gamut, .done = done};
static const struct wp_image_description_v1_listener image_listener = {.failed = failed, .ready = accepted};
static const struct wp_presentation_feedback_listener feedback_listener = {output, presented, discarded};

int plane_close(struct plane *p) {
    if (p->queue) wl_display_dispatch_queue_pending(p->display, p->queue);
    int count = p->presented;
    if (p->feedback) wp_presentation_feedback_destroy(p->feedback);
    if (p->buffer) wl_buffer_destroy(p->buffer);
    if (p->color) wp_color_management_surface_v1_destroy(p->color);
    if (p->description) wp_image_description_v1_destroy(p->description);
    if (p->manager) wp_color_manager_v1_destroy(p->manager);
    if (p->presentation) wp_presentation_destroy(p->presentation);
    if (p->shm) wl_shm_destroy(p->shm);
    if (p->registry) wl_registry_destroy(p->registry);
    if (p->queue) wl_event_queue_destroy(p->queue);
    free(p);
    return count;
}

struct plane *plane_open(struct wl_display *display, struct wl_surface *surface, int pq) {
    struct plane *p = calloc(1, sizeof *p);
    if (!p) return NULL;
    p->display = display;
    p->surface = surface;
    p->primaries = pq ? WP_COLOR_MANAGER_V1_PRIMARIES_BT2020 : WP_COLOR_MANAGER_V1_PRIMARIES_DISPLAY_P3;
    p->transfer = pq ? WP_COLOR_MANAGER_V1_TRANSFER_FUNCTION_ST2084_PQ : WP_COLOR_MANAGER_V1_TRANSFER_FUNCTION_GAMMA22;
    p->queue = wl_display_create_queue(display);
    if (!p->queue) goto fail;
    struct wl_display *wrapper = wl_proxy_create_wrapper(display);
    if (!wrapper) goto fail;
    wl_proxy_set_queue((struct wl_proxy *)wrapper, p->queue);
    p->registry = wl_display_get_registry(wrapper);
    wl_proxy_wrapper_destroy(wrapper);
    wl_registry_add_listener(p->registry, &registry_listener, p);
    if (wl_display_roundtrip_queue(display, p->queue) < 0 || !p->manager || !p->presentation || !p->shm) goto fail;
    wl_shm_add_listener(p->shm, &shm_listener, p);
    wp_presentation_add_listener(p->presentation, &presentation_listener, p);
    wp_color_manager_v1_add_listener(p->manager, &manager_listener, p);
    if (wl_display_roundtrip_queue(display, p->queue) < 0 ||
        !(p->xr30 && p->parametric && p->intent && p->gamut && p->tf)) goto fail;
    struct wp_image_description_creator_params_v1 *params = wp_color_manager_v1_create_parametric_creator(p->manager);
    wp_image_description_creator_params_v1_set_tf_named(params, p->transfer);
    wp_image_description_creator_params_v1_set_primaries_named(params, p->primaries);
    p->description = wp_image_description_creator_params_v1_create(params);
    wp_image_description_v1_add_listener(p->description, &image_listener, p);
    // Image descriptions may become ready after the first sync. The
    // standalone test process has a hard timeout, including compositor I/O.
    for (int i = 0; i < 8 && !p->ready; ++i)
        if (wl_display_roundtrip_queue(display, p->queue) < 0) goto fail;
    if (p->ready != 1) goto fail;
    p->color = wp_color_manager_v1_get_surface(p->manager, surface);
    wp_color_management_surface_v1_set_image_description(p->color, p->description,
                                                         WP_COLOR_MANAGER_V1_RENDER_INTENT_PERCEPTUAL);
    return p;
fail:
    plane_close(p);
    return NULL;
}

int plane_draw(struct plane *p, const uint8_t *pixels) {
    enum { width = 1024, height = 32, size = width * height * 4 };
    if (wl_display_dispatch_queue_pending(p->display, p->queue) < 0) return -1;
    if (!p->buffer) {
        int fd = memfd_create("oak-test-plane", MFD_CLOEXEC);
        if (fd < 0) return -1;
        if (ftruncate(fd, size) || write(fd, pixels, size) != size) {
            close(fd);
            return -1;
        }
        struct wl_shm_pool *pool = wl_shm_create_pool(p->shm, fd, size);
        close(fd);
        p->buffer = wl_shm_pool_create_buffer(pool, 0, width, height, width * 4, WL_SHM_FORMAT_XRGB2101010);
        wl_shm_pool_destroy(pool);
    }
    if (!p->feedback) {
        p->feedback = wp_presentation_feedback(p->presentation, p->surface);
        wp_presentation_feedback_add_listener(p->feedback, &feedback_listener, p);
    }
    wl_surface_attach(p->surface, p->buffer, 0, 0);
    wl_surface_damage_buffer(p->surface, 0, 0, width, height);
    return 0;
}
