// Standalone, one-frame protocol test. Run once per mode under timeout.
#define _GNU_SOURCE
#include <stdio.h>
#include <string.h>
#include <sys/mman.h>
#include <unistd.h>
#include "xdg-shell.h"
#include "presentation-time.h"
#include "color-management-v1.h"

static struct wl_compositor *compositor;
static struct wl_shm *shm;
static struct wl_subcompositor *subcompositor;
static struct xdg_wm_base *shell;
static struct wp_presentation *presentation;
static struct wp_color_manager_v1 *manager;
static int configured, ready, result, xr30, parametric, perceptual;
static uint32_t primaries, transfer;
static int has_primaries, has_transfer;

static void global(void *ctx, struct wl_registry *registry, uint32_t id,
                   const char *name, uint32_t version) {
#define BIND(type, target) \
    if (!strcmp(name, type##_interface.name)) \
        target = wl_registry_bind(registry, id, &type##_interface, 1)
    BIND(wl_compositor, compositor);
    BIND(wl_shm, shm);
    BIND(wl_subcompositor, subcompositor);
    BIND(xdg_wm_base, shell);
    BIND(wp_presentation, presentation);
    BIND(wp_color_manager_v1, manager);
#undef BIND
}
static void removed(void *ctx, struct wl_registry *r, uint32_t id) {}
static void format(void *ctx, struct wl_shm *s, uint32_t value) {
    xr30 |= value == WL_SHM_FORMAT_XRGB2101010;
}
static void ping(void *ctx, struct xdg_wm_base *s, uint32_t serial) {
    xdg_wm_base_pong(s, serial);
}
static void clock_id(void *ctx, struct wp_presentation *p, uint32_t id) {}
static void intent(void *ctx, struct wp_color_manager_v1 *m, uint32_t v) {
    perceptual |= v == WP_COLOR_MANAGER_V1_RENDER_INTENT_PERCEPTUAL;
}
static void feature(void *ctx, struct wp_color_manager_v1 *m, uint32_t v) {
    parametric |= v == WP_COLOR_MANAGER_V1_FEATURE_PARAMETRIC;
}
static void tf(void *ctx, struct wp_color_manager_v1 *m, uint32_t v) {
    has_transfer |= v == transfer;
}
static void gamut(void *ctx, struct wp_color_manager_v1 *m, uint32_t v) {
    has_primaries |= v == primaries;
}
static void done(void *ctx, struct wp_color_manager_v1 *m) {}
static void failed(void *ctx, struct wp_image_description_v1 *d, uint32_t cause, const char *msg) {
    fprintf(stderr, "%s\n", msg);
    ready = -1;
}
static void accepted(void *ctx, struct wp_image_description_v1 *d, uint32_t id) {
    ready = 1;
}
static void configure(void *ctx, struct xdg_surface *s, uint32_t serial) {
    xdg_surface_ack_configure(s, serial);
    configured = 1;
}
static void resize(void *ctx, struct xdg_toplevel *t, int32_t w, int32_t h, struct wl_array *states) {}
static void closed(void *ctx, struct xdg_toplevel *t) { result = -1; }
static void output(void *ctx, struct wp_presentation_feedback *f, struct wl_output *o) {}
static void presented(void *ctx, struct wp_presentation_feedback *f, uint32_t hi, uint32_t lo,
                      uint32_t ns, uint32_t refresh, uint32_t seq_hi, uint32_t seq_lo, uint32_t flags) {
    printf("presented %u.%09u flags=%u\n", lo, ns, flags);
    result = 1;
}
static void discarded(void *ctx, struct wp_presentation_feedback *f) { result = -1; }

int main(int argc, char **argv) {
    enum { width = 1024, height = 32, size = width * height * 4 };
    enum { ui_width = 1056, ui_height = 96, ui_size = ui_width * ui_height * 4 };
    int embedded = argc == 3 && !strcmp(argv[2], "embedded");
    if (argc != 2 && !embedded) return 2;
    int bytes = size + (embedded ? ui_size : 0);
    primaries = WP_COLOR_MANAGER_V1_PRIMARIES_BT2020;
    if (!strcmp(argv[1], "pq")) transfer = WP_COLOR_MANAGER_V1_TRANSFER_FUNCTION_ST2084_PQ;
    else if (!strcmp(argv[1], "hlg")) transfer = WP_COLOR_MANAGER_V1_TRANSFER_FUNCTION_HLG;
    else if (!strcmp(argv[1], "p3") || !strcmp(argv[1], "srgb")) {
        primaries = !strcmp(argv[1], "p3") ? WP_COLOR_MANAGER_V1_PRIMARIES_DISPLAY_P3
                                           : WP_COLOR_MANAGER_V1_PRIMARIES_SRGB;
        transfer = WP_COLOR_MANAGER_V1_TRANSFER_FUNCTION_GAMMA22;
    } else return 2;

    struct wl_display *display = wl_display_connect(NULL);
    if (!display) return 1;
    struct wl_registry *registry = wl_display_get_registry(display);
    wl_registry_add_listener(registry, &(struct wl_registry_listener){global, removed}, NULL);
    if (wl_display_roundtrip(display) < 0 || !manager || !presentation || !shell || !shm || !compositor)
        return 1;
    wl_shm_add_listener(shm, &(struct wl_shm_listener){format}, NULL);
    xdg_wm_base_add_listener(shell, &(struct xdg_wm_base_listener){ping}, NULL);
    wp_presentation_add_listener(presentation, &(struct wp_presentation_listener){clock_id}, NULL);
    wp_color_manager_v1_add_listener(manager, &(struct wp_color_manager_v1_listener){
        .supported_intent = intent, .supported_feature = feature, .supported_tf_named = tf,
        .supported_primaries_named = gamut, .done = done}, NULL);
    if (wl_display_roundtrip(display) < 0) return 1;
    printf("%s XR30=%d parametric=%d perceptual=%d primaries=%d transfer=%d\n",
           argv[1], xr30, parametric, perceptual, has_primaries, has_transfer);
    if (!(xr30 && parametric && perceptual && has_primaries && has_transfer)) return 3;

    struct wp_image_description_creator_params_v1 *params =
        wp_color_manager_v1_create_parametric_creator(manager);
    wp_image_description_creator_params_v1_set_tf_named(params, transfer);
    wp_image_description_creator_params_v1_set_primaries_named(params, primaries);
    struct wp_image_description_v1 *description = wp_image_description_creator_params_v1_create(params);
    wp_image_description_v1_add_listener(description, &(struct wp_image_description_v1_listener){
        .failed = failed, .ready = accepted}, NULL);
    struct wl_surface *surface = wl_compositor_create_surface(compositor);
    struct xdg_surface *xdg = xdg_wm_base_get_xdg_surface(shell, surface);
    xdg_surface_add_listener(xdg, &(struct xdg_surface_listener){configure}, NULL);
    struct xdg_toplevel *top = xdg_surface_get_toplevel(xdg);
    xdg_toplevel_add_listener(top, &(struct xdg_toplevel_listener){.configure = resize, .close = closed}, NULL);
    xdg_toplevel_set_title(top, "Oak XR30 probe");
    wl_surface_commit(surface);
    while ((!configured || !ready) && ready >= 0 && !result)
        if (wl_display_dispatch(display) < 0) return 1;
    if (ready != 1 || result) return 1;

    struct wl_surface *video = surface;
    if (embedded) {
        if (!subcompositor) return 3;
        video = wl_compositor_create_surface(compositor);
        struct wl_subsurface *child = wl_subcompositor_get_subsurface(subcompositor, video, surface);
        wl_subsurface_set_position(child, 16, 40);
    }
    int fd = memfd_create("oak-xr30", MFD_CLOEXEC);
    if (fd < 0 || ftruncate(fd, bytes)) return 1;
    uint32_t *pixels = mmap(NULL, bytes, PROT_READ | PROT_WRITE, MAP_SHARED, fd, 0);
    if (pixels == MAP_FAILED || fread(pixels, 1, bytes, stdin) != (size_t)bytes) return 1;
    for (unsigned i = 0; i < width; i++)
        if ((pixels[i] & 0x3fffffff) != (i << 20 | i << 10 | i)) return 1;
    if (embedded) {
        const uint32_t *ui = pixels + width * height;
        if ((ui[0] & 0xffffff) != 0x1a1d23) return 1;
        unsigned bright = 0;
        for (unsigned i = 0; i < ui_width * 40; ++i) {
            uint32_t p = ui[i];
            if ((p & 255) > 180 && ((p >> 8) & 255) > 180 && ((p >> 16) & 255) > 180)
                ++bright;
        }
        if (bright < 32) return 1;
    }
    struct wl_shm_pool *pool = wl_shm_create_pool(shm, fd, bytes);
    struct wl_buffer *buffer = wl_shm_pool_create_buffer(pool, 0, width, height, width * 4,
                                                        WL_SHM_FORMAT_XRGB2101010);
    if (embedded) {
        struct wl_buffer *ui = wl_shm_pool_create_buffer(pool, size, ui_width, ui_height,
                                                        ui_width * 4, WL_SHM_FORMAT_XRGB8888);
        wl_surface_attach(surface, ui, 0, 0);
        wl_surface_damage(surface, 0, 0, ui_width, ui_height);
    }
    close(fd);
    munmap(pixels, bytes);
    wl_shm_pool_destroy(pool);
    struct wp_color_management_surface_v1 *color = wp_color_manager_v1_get_surface(manager, video);
    wp_color_management_surface_v1_set_image_description(color, description,
                                                         WP_COLOR_MANAGER_V1_RENDER_INTENT_PERCEPTUAL);
    struct wp_presentation_feedback *feedback = wp_presentation_feedback(presentation, video);
    wp_presentation_feedback_add_listener(feedback, &(struct wp_presentation_feedback_listener){
        output, presented, discarded}, NULL);
    wl_surface_attach(video, buffer, 0, 0);
    wl_surface_damage(video, 0, 0, width, height);
    if (embedded) wl_surface_commit(video);
    wl_surface_commit(surface);
    while (!result)
        if (wl_display_dispatch(display) < 0) return 1;
    wl_display_disconnect(display);
    return result == 1 ? 0 : 1;
}
