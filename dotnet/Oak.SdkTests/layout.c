#include <quercus_engine.h>
#include <string.h>

_Static_assert(sizeof(Rational) == 16, "Unexpected Rational size");
_Static_assert(offsetof(Rational, num) == 0 && offsetof(Rational, den) == 8, "Rational field order");

int main(void) {
    void *session = quercus_editor_new();
    if (!session) return 1;
    void *project = quercus_editor_project(session);
    const char *name = "素材 · 序列一 🎬";
    uint64_t id = quercus_editor_create_sequence(session, (const uint8_t *)name, strlen(name));
    int result = 1;
    if (project && quercus_node_id_is_valid(id) &&
        quercus_sequence_set_video_params(project, id, 3840, 2160, 30000, 1001)) {
        Rational rate = quercus_sequence_frame_rate(project, id);
        int32_t w, h;
        uint8_t text[128];
        if (quercus_sequence_geometry(project, id, &w, &h) && w == 3840 && h == 2160 &&
            rate.num == 30000 && rate.den == 1001 &&
            quercus_node_label(project, id, text, sizeof text) == (int32_t)strlen(name) &&
            memcmp(text, name, strlen(name)) == 0)
            result = 0;
    }
    if (project) quercus_project_release(project);
    quercus_editor_release(session);
    return result;
}
