// CPU wall times and the last available asynchronous GPU pass timer.
#include <time.h>

struct histogram { unsigned bins[10001], count; };

static uint64_t timestamp(void) {
    struct timespec ts;
    clock_gettime(CLOCK_MONOTONIC, &ts);
    return (uint64_t)ts.tv_sec * 1000000000 + ts.tv_nsec;
}

static void record(struct histogram *h, uint64_t ns) {
    uint64_t bin = ns / 10000;
    h->bins[bin < 10000 ? bin : 10000]++;
    h->count++;
}

static double percentile(struct histogram *h, unsigned percent) {
    unsigned n = 0;
    for (unsigned i = 0; i <= 10000; i++) {
        n += h->bins[i];
        if (n * 100 >= percent * h->count) return i * .01;
    }
    return 100;
}

static void report(const char *name, struct histogram *h) {
    if (h->count)
        fprintf(stderr, "%s samples=%u p50=%.2fms p95=%.2fms\n",
                name, h->count, percentile(h, 50), percentile(h, 95));
}

static void shader_time(void *priv, const struct pl_render_info *info) {
    if (info->pass->num_samples) record(priv, info->pass->last);
}
