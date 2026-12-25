// Exercise backpressure without a display. A full queue must return before
// acquiring a swapchain or dereferencing the dummy frame.
#define _POSIX_C_SOURCE 200809L
#include <assert.h>
#include <wayland-client.h>

static int result, calls;
static int pending(struct wl_display *display, struct wl_event_queue *queue) {
    (void)display;
    (void)queue;
    ++calls;
    return result;
}
#define wl_display_dispatch_queue_pending pending
#include "gpu.c"

int main(void) {
    if (can_pack_half()) {
        assert(verify_half());
        // Strided input and both aligned and unaligned host mappings.
        float rows[24] = {0};
        for (int i = 0; i < 8; i++) {
            rows[i] = 1.0f;
            rows[12 + i] = -0.5f;
        }
        for (int offset = 8; offset <= 9; ++offset) {
            _Alignas(16) uint16_t out[26] = {0};
            out[offset - 1] = 0xa55a;
            out[offset + 16] = 0x5aa5;
            pack_half_frame(rows, 12, out + offset, 8, 2);
            assert(out[offset - 1] == 0xa55a && out[offset + 16] == 0x5aa5);
            for (int i = 0; i < 8; ++i) {
                assert(out[offset + i] == 0x3c00);
                assert(out[offset + 8 + i] == 0xb800);
            }
        }
    }
    assert(output_mode(false, false, 10, pl_color_space_hdr10) == 10);
    assert(output_mode(true, false, 10, pl_color_space_hdr10) == 10);
    struct pl_color_space mismatch = pl_color_space_hdr10;
    mismatch.primaries = PL_COLOR_PRIM_BT_709;
    assert(!output_mode(true, false, 10, mismatch));
    assert(!output_mode(false, false, 10, pl_color_space_srgb));
    assert(!output_mode(true, false, 8, pl_color_space_hdr10));
    assert(output_mode(true, false, 8, pl_color_space_srgb) == 8);
    assert(output_mode(true, true, 10, pl_color_space_srgb) == 8);
    assert(output_mode(true, false, 10, (struct pl_color_space){0}) == 8);
    assert(!output_mode(true, true, 10, pl_color_space_hdr10));
    assert(!output_mode(true, false, 6, pl_color_space_srgb));
    struct pl_color_space wide = pl_color_space_srgb;
    wide.primaries = PL_COLOR_PRIM_BT_2020;
    assert(!output_mode(true, false, 10, wide));
    puts("OUTPUT_MODES_OK");
    struct gpu_plane plane = {0};
    struct feedback *f = &plane.feedback;
    const size_t n = sizeof(f->pending) / sizeof(f->pending[0]);
    assert(!feedback_full(f));
    for (size_t i = 0; i < n; i++)
        f->pending[i] = (struct wp_presentation_feedback *)&plane;
    assert(feedback_full(f));
    float pixel = 0;
    assert(gpu_preview(&plane, &pixel, 640, 360, 1, 42) == 2);
    assert(calls == 1 && !f->requested && !f->last_presented_tag);
    result = -1;
    assert(gpu_preview(&plane, &pixel, 640, 360, 1, 42) == 1);
    assert(calls == 2);
    for (size_t i = 0; i < n; i++) {
        struct wp_presentation_feedback *saved = f->pending[i];
        f->pending[i] = NULL;
        assert(!feedback_full(f));
        f->pending[i] = saved;
    }
    puts("FEEDBACK_BACKPRESSURE_OK");
}
