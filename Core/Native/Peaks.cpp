#include <emmintrin.h>
#include <cmath>

// SSE2 is available on every x64 CPU. Keep the accumulator second so NaNs
// are ignored just like the managed comparison. No writes to the stream.
extern "C" __declspec(dllexport) void StereoPeaks(
    const float* samples, int offset, int frames, float* left, float* right) noexcept
{
    const float* p = samples + offset;
    const auto sign = _mm_set1_ps(-0.0f);
    __m128 a = _mm_setzero_ps(), b = a, c = a, d = a;
    for (; frames >= 8; frames -= 8, p += 16) {
        a = _mm_max_ps(_mm_andnot_ps(sign, _mm_loadu_ps(p)), a);
        b = _mm_max_ps(_mm_andnot_ps(sign, _mm_loadu_ps(p + 4)), b);
        c = _mm_max_ps(_mm_andnot_ps(sign, _mm_loadu_ps(p + 8)), c);
        d = _mm_max_ps(_mm_andnot_ps(sign, _mm_loadu_ps(p + 12)), d);
    }
    float lanes[4];
    _mm_storeu_ps(lanes, _mm_max_ps(_mm_max_ps(a, b), _mm_max_ps(c, d)));
    float l = lanes[0] > lanes[2] ? lanes[0] : lanes[2];
    float r = lanes[1] > lanes[3] ? lanes[1] : lanes[3];
    for (; frames > 0; --frames, p += 2) {
        if (std::abs(p[0]) > l) l = std::abs(p[0]);
        if (std::abs(p[1]) > r) r = std::abs(p[1]);
    }
    *left = l;
    *right = r;
}
