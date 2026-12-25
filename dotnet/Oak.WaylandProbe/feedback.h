// Each feedback is tied to the next WSI commit on the child, not to the UI.
#include <wayland-client.h>
#include "presentation-time.h"
#include <time.h>
#include <string.h>

struct feedback {
    struct wl_display *display;
    struct wl_surface *surface;
    struct wl_event_queue *queue;
    struct wl_registry *registry;
    struct wp_presentation *presentation;
    struct wp_presentation_feedback *pending[32];
    unsigned presented, discarded, requested;
    uint64_t unique_frames, tag, last_presented_tag, pending_tags[32];
    clockid_t clock;
    uint64_t last, max_gap;
};

static void announced(void *data, struct wl_registry *registry, uint32_t id,
                      const char *name, uint32_t version) {
    (void)version;
    struct feedback *f = data;
    if (!f->presentation && !strcmp(name, wp_presentation_interface.name))
        f->presentation = wl_registry_bind(registry, id, &wp_presentation_interface, 1);
}
static void gone(void *data, struct wl_registry *registry, uint32_t id) {
    (void)data; (void)registry; (void)id;
}
static void clock_id(void *data, struct wp_presentation *p, uint32_t id) {
    (void)p;
    ((struct feedback *)data)->clock = (clockid_t)id;
}
static void output(void *data, struct wp_presentation_feedback *p, struct wl_output *o) {
    (void)data; (void)p; (void)o;
}
static void finished(struct feedback *f, struct wp_presentation_feedback *p) {
    for (int i = 0; i < 32; ++i)
        if (f->pending[i] == p) f->pending[i] = NULL;
    wp_presentation_feedback_destroy(p);
}
static void discarded(void *data, struct wp_presentation_feedback *p) {
    struct feedback *f = data;
    f->discarded++;
    finished(f, p);
}
static void presented(void *data, struct wp_presentation_feedback *p, uint32_t hi, uint32_t lo,
                      uint32_t ns, uint32_t refresh, uint32_t seq_hi, uint32_t seq_lo, uint32_t flags) {
    (void)refresh; (void)seq_hi; (void)seq_lo; (void)flags;
    struct feedback *f = data;
    uint64_t now = (((uint64_t)hi << 32) | lo) * 1000000000 + ns;
    if (f->presented > 0 && now >= f->last && now - f->last > f->max_gap)
        f->max_gap = now - f->last;
    f->last = now;
    for (int i = 0; i < 32; ++i)
        if (f->pending[i] == p) {
            // A redraw of an already displayed buffer is not a new video frame.
            if (f->pending_tags[i] != f->last_presented_tag) f->unique_frames++;
            f->last_presented_tag = f->pending_tags[i];
            break;
        }
    f->presented++;
    if (f->presented % 900 == 0)
        fprintf(stderr, "presented=%u discarded=%u max_gap_ms=%.2f\n", f->presented, f->discarded, f->max_gap / 1e6);
    finished(f, p);
}
static bool feedback_init(struct feedback *f, struct wl_display *d, struct wl_surface *s) {
    static const struct wl_registry_listener registry = {announced, gone};
    static const struct wp_presentation_listener listener = {clock_id};
    f->display = d;
    f->surface = s;
    f->queue = wl_display_create_queue(d);
    if (!f->queue) return false;
    struct wl_display *wrapper = wl_proxy_create_wrapper(d);
    if (!wrapper) return false;
    wl_proxy_set_queue((struct wl_proxy *)wrapper, f->queue);
    f->registry = wl_display_get_registry(wrapper);
    wl_proxy_wrapper_destroy(wrapper);
    if (!f->registry || wl_registry_add_listener(f->registry, &registry, f) < 0 ||
        wl_display_roundtrip_queue(d, f->queue) < 0 || !f->presentation) return false;
    return wp_presentation_add_listener(f->presentation, &listener, f) == 0;
}
static inline bool feedback_full(const struct feedback *f) {
    for (size_t i = 0; i < sizeof(f->pending) / sizeof(f->pending[0]); ++i)
        if (!f->pending[i]) return false;
    return true;
}

static bool feedback_request(struct feedback *f) {
    static const struct wp_presentation_feedback_listener listener = {output, presented, discarded};
    if (wl_display_dispatch_queue_pending(f->display, f->queue) < 0) return false;
    for (int i = 0; i < 32; ++i) {
        if (f->pending[i]) continue;
        f->pending[i] = wp_presentation_feedback(f->presentation, f->surface);
        if (!f->pending[i]) return false;
        f->pending_tags[i] = f->tag;
        f->requested++;
        return wp_presentation_feedback_add_listener(f->pending[i], &listener, f) == 0;
    }
    return false;
}
static unsigned feedback_close(struct feedback *f) {
    if (f->queue) wl_display_dispatch_queue_pending(f->display, f->queue);
    for (int i = 0; i < 32; ++i)
        if (f->pending[i]) wp_presentation_feedback_destroy(f->pending[i]);
    if (f->presentation) wp_presentation_destroy(f->presentation);
    if (f->registry) wl_registry_destroy(f->registry);
    if (f->queue) wl_event_queue_destroy(f->queue);
    struct timespec ts;
    if (f->last && clock_gettime(f->clock, &ts) == 0) {
        uint64_t now = (uint64_t)ts.tv_sec * 1000000000 + ts.tv_nsec;
        fprintf(stderr, "final_age_ms=%.2f\n", now > f->last ? (now - f->last) / 1e6 : 0);
    }
    fprintf(stderr, "feedback requested=%u presented=%u discarded=%u max_gap_ms=%.2f\n",
        f->requested, f->presented, f->discarded, f->max_gap / 1e6);
    return f->presented;
}
