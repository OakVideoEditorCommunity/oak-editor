// Fixed smoke-test sequence, restricted to the test's private KWin process.
#define _GNU_SOURCE
#include <linux/input-event-codes.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>
#include <sys/socket.h>
#include <unistd.h>
#include "fake-input.h"

static struct org_kde_kwin_fake_input *input;
static void added(void *data, struct wl_registry *registry, uint32_t name,
                  const char *interface, uint32_t version) {
    if (version >= 5 && !strcmp(interface, org_kde_kwin_fake_input_interface.name))
        input = wl_registry_bind(registry, name, &org_kde_kwin_fake_input_interface, 5);
}
static void removed(void *data, struct wl_registry *registry, uint32_t name) {}
static const struct wl_registry_listener listener = { added, removed };

static int point(const char *label) {
    char line[1024], name[32];
    int x, y;
    while (fgets(line, sizeof line, stdin)) {
        if (sscanf(line, "INPUT %31s %d %d", name, &x, &y) != 3) continue;
        if (strcmp(name, label)) return 0;
        org_kde_kwin_fake_input_pointer_motion_absolute(input, wl_fixed_from_int(x), wl_fixed_from_int(y));
        return 1;
    }
    return 0;
}

int main(int argc, char **argv) {
    if (argc != 2) return 1;
    struct wl_display *display = wl_display_connect("oak-editor-input");
    if (!display) return 2;
    struct ucred peer;
    socklen_t len = sizeof peer;
    if (getsockopt(wl_display_get_fd(display), SOL_SOCKET, SO_PEERCRED, &peer, &len)
        || peer.pid != atoi(argv[1]) || peer.uid != getuid()) return 3;
    struct wl_registry *registry = wl_display_get_registry(display);
    wl_registry_add_listener(registry, &listener, NULL);
    if (wl_display_roundtrip(display) < 0 || !input) return 4;
    org_kde_kwin_fake_input_authenticate(input, "Oak test", "Virtual timeline interaction");
    org_kde_kwin_fake_input_pointer_motion(input, wl_fixed_from_int(1), 0);
    if (wl_display_roundtrip(display) < 0) return 5;
    const char *steps[] = {"target", "ruler", "cut", "wheel", "vertical", "undo",
                           "select", "extend", "delete", "undelete", "reselect", "reextend", "box-start", "box-end", "drag", "drop", "restore",
                           "cancel-drag", "escape", "single", "overlap", "overwrite",
                           "trim-head", "trim-drop", "trim-undo", "trim-tail", "trim-end", "tail-undo",
                           "effect-drag", "effect-drop", "graph-drag", "graph-drop",
                           "parameter-jump", "node-start", "node-end", "wire-cut", "wire-output", "wire-input", "wire-undo",
                           "media-box", "media-select", "media-start", "media-end"};
    for (size_t i = 0; i < sizeof steps / sizeof *steps; ++i) {
        const char *step = steps[i];
        if (!point(step) || wl_display_roundtrip(display) < 0) return 6;
        usleep(60000);
        if (!strcmp(step, "media-box") || !strcmp(step, "media-start") || !strcmp(step, "box-start") || !strcmp(step, "node-start") || !strcmp(step, "wire-output") ||
            !strcmp(step, "effect-drag") || !strcmp(step, "graph-drag")) {
            org_kde_kwin_fake_input_button(input, BTN_LEFT, WL_POINTER_BUTTON_STATE_PRESSED);
            if (wl_display_roundtrip(display) < 0) return 11;
            usleep(60000);
            org_kde_kwin_fake_input_pointer_motion(input, wl_fixed_from_int(14), 0);
        } else if (!strcmp(step, "drag") || !strcmp(step, "cancel-drag") || !strcmp(step, "overlap") ||
            !strcmp(step, "trim-head") || !strcmp(step, "trim-tail")) {
            org_kde_kwin_fake_input_button(input, BTN_LEFT, WL_POINTER_BUTTON_STATE_PRESSED);
            if (wl_display_roundtrip(display) < 0) return 8;
            usleep(60000);
            org_kde_kwin_fake_input_pointer_motion(input, wl_fixed_from_int(!strcmp(step, "trim-tail") ? -32 : 48), 0);
        } else if (!strcmp(step, "escape")) {
            org_kde_kwin_fake_input_keyboard_key(input, KEY_ESC, WL_KEYBOARD_KEY_STATE_PRESSED);
            org_kde_kwin_fake_input_keyboard_key(input, KEY_ESC, WL_KEYBOARD_KEY_STATE_RELEASED);
            if (wl_display_roundtrip(display) < 0) return 9;
            usleep(60000);
            org_kde_kwin_fake_input_button(input, BTN_LEFT, WL_POINTER_BUTTON_STATE_RELEASED);
        } else if (!strcmp(step, "media-select") || !strcmp(step, "media-end") || !strcmp(step, "box-end") || !strcmp(step, "node-end") || !strcmp(step, "wire-input") ||
                   !strcmp(step, "drop") || !strcmp(step, "overwrite") ||
                   !strcmp(step, "graph-drop") || !strcmp(step, "effect-drop") ||
                   !strcmp(step, "trim-drop") || !strcmp(step, "trim-end")) {
            if (!strcmp(step, "drop")) {
                org_kde_kwin_fake_input_axis(input, WL_POINTER_AXIS_HORIZONTAL_SCROLL, wl_fixed_from_int(90));
                if (wl_display_roundtrip(display) < 0) return 10;
                usleep(60000);
            }
            org_kde_kwin_fake_input_button(input, BTN_LEFT, WL_POINTER_BUTTON_STATE_RELEASED);
        } else if (!strcmp(step, "target") || !strcmp(step, "ruler") || !strcmp(step, "select") || !strcmp(step, "reselect") ||
                   !strcmp(step, "parameter-jump") || !strcmp(step, "wire-cut") ||
                   !strcmp(step, "extend") || !strcmp(step, "reextend") || !strcmp(step, "single")) {
            if (!strcmp(step, "extend") || !strcmp(step, "reextend") || !strcmp(step, "single")) org_kde_kwin_fake_input_keyboard_key(input, KEY_LEFTCTRL, WL_KEYBOARD_KEY_STATE_PRESSED);
            org_kde_kwin_fake_input_button(input, BTN_LEFT, WL_POINTER_BUTTON_STATE_PRESSED);
            org_kde_kwin_fake_input_button(input, BTN_LEFT, WL_POINTER_BUTTON_STATE_RELEASED);
            if (!strcmp(step, "extend") || !strcmp(step, "reextend") || !strcmp(step, "single")) org_kde_kwin_fake_input_keyboard_key(input, KEY_LEFTCTRL, WL_KEYBOARD_KEY_STATE_RELEASED);
        } else if (!strcmp(step, "delete")) {
            org_kde_kwin_fake_input_keyboard_key(input, KEY_DELETE, WL_KEYBOARD_KEY_STATE_PRESSED);
            org_kde_kwin_fake_input_keyboard_key(input, KEY_DELETE, WL_KEYBOARD_KEY_STATE_RELEASED);
        } else if (!strcmp(step, "wheel")) {
            org_kde_kwin_fake_input_axis(input, WL_POINTER_AXIS_HORIZONTAL_SCROLL, wl_fixed_from_int(90));
        } else if (!strcmp(step, "vertical")) {
            org_kde_kwin_fake_input_axis(input, WL_POINTER_AXIS_VERTICAL_SCROLL, wl_fixed_from_int(30));
        } else {
            uint32_t key = !strcmp(step, "cut") ? KEY_K : KEY_Z;
            org_kde_kwin_fake_input_keyboard_key(input, KEY_LEFTCTRL, WL_KEYBOARD_KEY_STATE_PRESSED);
            org_kde_kwin_fake_input_keyboard_key(input, key, WL_KEYBOARD_KEY_STATE_PRESSED);
            org_kde_kwin_fake_input_keyboard_key(input, key, WL_KEYBOARD_KEY_STATE_RELEASED);
            org_kde_kwin_fake_input_keyboard_key(input, KEY_LEFTCTRL, WL_KEYBOARD_KEY_STATE_RELEASED);
        }
        if (wl_display_roundtrip(display) < 0) return 7;
    }
    while (fgets((char[1024]){0}, 1024, stdin)) {}
    org_kde_kwin_fake_input_destroy(input);
    wl_registry_destroy(registry);
    wl_display_disconnect(display);
    return 0;
}
