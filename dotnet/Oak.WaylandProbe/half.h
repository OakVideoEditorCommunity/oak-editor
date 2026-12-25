// RGBA rows can end in a single four-component pixel.
#include <stdbool.h>
#include <stddef.h>
#include <stdint.h>

#if defined(__x86_64__)
#include <immintrin.h>

__attribute__((target("avx,f16c")))
static void pack_half(const float *src, void *dst, size_t n) {
    size_t i = 0;
    for (; i + 8 <= n; i += 8) {
        __m128i values = _mm256_cvtps_ph(_mm256_loadu_ps(src + i), _MM_FROUND_TO_NEAREST_INT);
        // Staging memory is written once and consumed by the GPU. Avoid
        // reading each destination cache line into the CPU before writing.
        if (((uintptr_t)dst & 15) == 0)
            _mm_stream_si128((__m128i *)dst + i / 8, values);
        else
            _mm_storeu_si128((__m128i_u *)dst + i / 8, values);
    }
    if (i < n)
        _mm_storel_epi64((__m128i_u *)((uint16_t *)dst + i),
                         _mm_cvtps_ph(_mm_loadu_ps(src + i), _MM_FROUND_TO_NEAREST_INT));
}

static bool can_pack_half(void) {
    return __builtin_cpu_supports("f16c") && __builtin_cpu_supports("avx");
}

#define unpack_half _cvtsh_ss

#elif defined(__aarch64__)
#include <arm_neon.h>

// Baseline AArch64 NEON supports float conversion without FP16 arithmetic.
static bool can_pack_half(void) { return true; }

static void pack_half(const float *src, void *dst, size_t n) {
    for (size_t i = 0; i < n; i += 4) {
        float16x4_t values = vcvt_f16_f32(vld1q_f32(src + i));
        vst1_u16((uint16_t *)dst + i, vreinterpret_u16_f16(values));
    }
}

static float unpack_half(uint16_t bits) {
    return vgetq_lane_f32(vcvt_f32_f16(vreinterpret_f16_u16(vdup_n_u16(bits))), 0);
}
#else
#error "Unsupported preview architecture"
#endif

// Finish all rows before handing the mapped buffer to the GPU. A single
// fence per frame orders the non-temporal stores from every row.
static inline void pack_half_frame(const float *src, size_t stride, void *dst,
                                   size_t values, size_t rows) {
    for (size_t y = 0; y < rows; ++y)
        pack_half(src + y * stride, (uint8_t *)dst + y * values * sizeof(uint16_t), values);
#if defined(__x86_64__)
    _mm_sfence();
#endif
}

#if defined(__x86_64__)
__attribute__((target("avx,f16c")))
#endif
static bool verify_half(void) {
    float ramp[1024];
    _Alignas(16) uint16_t half[1024];
    for (int i = 0; i < 1024; i++) ramp[i] = i / 1023.0f;
    pack_half_frame(ramp, 508, half, 508, 2);
    pack_half_frame(ramp + 1016, 8, half + 1016, 8, 1);
    for (int i = 0; i < 1024; i++)
        if ((int)(unpack_half(half[i]) * 1023 + .5f) != i) return false;
    return true;
}
