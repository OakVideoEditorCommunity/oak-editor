#include <quercus_engine.h>
#include <assert.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

int main(void) {
    void *session = quercus_editor_new();
    assert(session);
    uint64_t sequence = quercus_editor_create_sequence(session, (const uint8_t *)"A", 1);
    assert(quercus_editor_set_current_sequence(session, sequence));
    void *project = quercus_editor_project(session);
    assert(project);
    const char *label = "章节一";
    QuercusEditParams p = {.rate = {3, 1}, .name = (const uint8_t *)label, .name_len = strlen(label)};
    QuercusEditResult result;
    assert(quercus_editor_edit(session, QUERCUS_EDITOP_MARKERADD, &p, &result, NULL, 0) == 0);
    assert(quercus_editor_marker_count(session) == 1);
    p.enabled = true;
    p.range = (TimeRange){.in_ = {2, 1}, .out = {6, 1}};
    assert(quercus_editor_edit(session, QUERCUS_EDITOP_WORKAREASET, &p, &result, NULL, 0) == 0);
    bool modified = quercus_project_modified(project);
    int32_t size = quercus_editor_save_to_bytes(session, NULL, 0);
    assert(size > 0);
    uint8_t *xml = malloc((size_t)size + 1);
    assert(xml);
    assert(quercus_editor_save_to_bytes(session, xml, size + 1) == size);
    assert(xml[size] == 0 && quercus_project_modified(project) == modified);
    int32_t version, error;
    void *restored = quercus_project_load_from_bytes(xml, size, &version, &error);
    assert(restored && version == 0 && error == 0);
    void *copy = quercus_editor_from_project_handle(restored);
    assert(copy);
    uint8_t text[64];
    TimeRange range;
    int markers = quercus_editor_marker_count(copy);
    bool workarea = quercus_editor_workarea(copy, &range);
    fprintf(stderr, "restored markers=%d workarea=%d\n", markers, workarea);
    int ok = markers == 1 && workarea && range.in_.num == 2 && range.in_.den == 1 &&
        range.out.num == 6 && range.out.den == 1 &&
        quercus_editor_marker_name_at(copy, 0, text, sizeof text) == (int32_t)strlen(label) &&
        memcmp(text, label, strlen(label)) == 0;
    quercus_editor_release(copy);
    quercus_project_release(project);
    quercus_editor_release(session);
    free(xml);
    return ok ? 0 : 1;
}
