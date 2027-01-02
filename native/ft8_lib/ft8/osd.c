#include "osd.h"
#include "constants.h"

#include <math.h>
#include <string.h>

#define OSD_N FTX_LDPC_N
#define OSD_K FTX_LDPC_K
#define OSD_M FTX_LDPC_M

static inline int popcount64(uint64_t x)
{
#if defined(__GNUC__) || defined(__clang__)
    return __builtin_popcountll(x);
#else
    x = x - ((x >> 1) & 0x5555555555555555ULL);
    x = (x & 0x3333333333333333ULL) + ((x >> 2) & 0x3333333333333333ULL);
    return (int)((((x + (x >> 4)) & 0x0F0F0F0F0F0F0F0FULL) * 0x0101010101010101ULL) >> 56);
#endif
}

// Sort 174 indices in descending order of |rank_llr[idx]| (Shell sort, ~1.5 us, zero alloc).
static void sort_indices_desc(const float* abs_rank, uint8_t order[OSD_N])
{
    static const int gaps[] = { 57, 23, 10, 4, 1 };
    for (int i = 0; i < OSD_N; ++i)
        order[i] = (uint8_t)i;

    for (int g = 0; g < 5; ++g)
    {
        int gap = gaps[g];
        for (int i = gap; i < OSD_N; ++i)
        {
            uint8_t key = order[i];
            float kv = abs_rank[key];
            int j = i;
            while (j >= gap && abs_rank[order[j - gap]] < kv)
            {
                order[j] = order[j - gap];
                j -= gap;
            }
            order[j] = key;
        }
    }
}

static inline float lrb_discrepancy(const float lut[11][256], uint64_t lo, uint64_t hi)
{
    return lut[0][(uint8_t)(lo)]
         + lut[1][(uint8_t)(lo >> 8)]
         + lut[2][(uint8_t)(lo >> 16)]
         + lut[3][(uint8_t)(lo >> 24)]
         + lut[4][(uint8_t)(lo >> 32)]
         + lut[5][(uint8_t)(lo >> 40)]
         + lut[6][(uint8_t)(lo >> 48)]
         + lut[7][(uint8_t)(lo >> 56)]
         + lut[8][(uint8_t)(hi)]
         + lut[9][(uint8_t)(hi >> 8)]
         + lut[10][(uint8_t)(hi >> 16)];
}

static void build_lrb_lut(const float abs_lrb[OSD_M], float lut[11][256])
{
    for (int b = 0; b < 11; ++b)
    {
        int base = b * 8;
        int bits = (base + 8 <= OSD_M) ? 8 : (OSD_M - base);
        lut[b][0] = 0.0f;
        for (int bit = 0; bit < bits; ++bit)
        {
            float w = abs_lrb[base + bit];
            int step = 1 << bit;
            for (int m = 0; m < step; ++m)
                lut[b][m | step] = lut[b][m] + w;
        }
    }
}

bool osd174_decode(
    const float channel_llr[OSD_N],
    const float rank_llr[OSD_N],
    int osd_depth,
    uint8_t plain[OSD_N],
    float* out_d_ratio,
    float* out_gap,
    int* out_nhard)
{
    if (osd_depth < 0)
        return false;
    if (osd_depth > 2)
        osd_depth = 2;

    float abs_rank[OSD_N];
    float total_energy = 0.0f;
    for (int i = 0; i < OSD_N; ++i)
    {
        float r = fabsf(rank_llr[i]);
        abs_rank[i] = isfinite(r) ? r : 0.0f;
        float c = fabsf(channel_llr[i]);
        if (isfinite(c))
            total_energy += c;
    }
    if (!(total_energy > 1.0f))
        return false;

    uint8_t order[OSD_N];
    sort_indices_desc(abs_rank, order);

    // Build column-permuted 91 x 174 generator matrix packed as 3 x uint64_t per row.
    // Column c of mat holds original generator column src = order[c].
    uint64_t mat[OSD_K][3];
    memset(mat, 0, sizeof(mat));
    for (int c = 0; c < OSD_N; ++c)
    {
        int src = order[c];
        int cw = c >> 6;
        uint64_t cbit = 1ULL << (c & 63);
        if (src < OSD_K)
        {
            mat[src][cw] |= cbit;
        }
        else
        {
            const uint8_t* prow = kFTX_LDPC_generator[src - OSD_K];
            for (int r = 0; r < OSD_K; ++r)
            {
                if ((prow[r >> 3] >> (7 - (r & 7))) & 1u)
                    mat[r][cw] |= cbit;
            }
        }
    }

    // Systematic GF(2) Gauss-Jordan elimination over the first 91 linearly independent columns.
    for (int r = 0; r < OSD_K; ++r)
    {
        int piv_row = -1;
        int piv_col = -1;
        for (int c = r; c < OSD_N; ++c)
        {
            int cw = c >> 6;
            uint64_t cbit = 1ULL << (c & 63);
            for (int k = r; k < OSD_K; ++k)
            {
                if (mat[k][cw] & cbit)
                {
                    piv_row = k;
                    piv_col = c;
                    break;
                }
            }
            if (piv_row >= 0)
                break;
        }

        if (piv_row < 0)
            return false; // Should never happen for full-rank (174, 91) generator

        if (piv_row != r)
        {
            uint64_t t0 = mat[r][0], t1 = mat[r][1], t2 = mat[r][2];
            mat[r][0] = mat[piv_row][0];
            mat[r][1] = mat[piv_row][1];
            mat[r][2] = mat[piv_row][2];
            mat[piv_row][0] = t0;
            mat[piv_row][1] = t1;
            mat[piv_row][2] = t2;
        }

        if (piv_col != r)
        {
            // Swap column r and column piv_col across all 91 rows
            int rw = r >> 6, rb = r & 63;
            int pw = piv_col >> 6, pb = piv_col & 63;
            uint64_t rmask = 1ULL << rb;
            uint64_t pmask = 1ULL << pb;
            for (int k = 0; k < OSD_K; ++k)
            {
                uint64_t b1 = (mat[k][rw] >> rb) & 1ULL;
                uint64_t b2 = (mat[k][pw] >> pb) & 1ULL;
                if (b1 != b2)
                {
                    mat[k][rw] ^= rmask;
                    mat[k][pw] ^= pmask;
                }
            }
            uint8_t tmp = order[r];
            order[r] = order[piv_col];
            order[piv_col] = tmp;
        }

        int rw = r >> 6;
        uint64_t rmask = 1ULL << (r & 63);
        uint64_t p0 = mat[r][0], p1 = mat[r][1], p2 = mat[r][2];
        for (int k = 0; k < OSD_K; ++k)
        {
            if (k != r && (mat[k][rw] & rmask))
            {
                mat[k][0] ^= p0;
                mat[k][1] ^= p1;
                mat[k][2] ^= p2;
            }
        }
    }

    // Extract the 83 LRB parity columns (91..173) into two 64-bit words per basis row.
    // Bits 91..127 (37 bits) = mat[r][1] >> 27; bits 128..154 (27 bits) = mat[r][2] << 37;
    // bits 155..173 (19 bits) = (mat[r][2] >> 27) & 0x7FFFFULL.
    uint64_t g_lo[OSD_K];
    uint64_t g_hi[OSD_K];
    for (int r = 0; r < OSD_K; ++r)
    {
        g_lo[r] = (mat[r][1] >> 27) | (mat[r][2] << 37);
        g_hi[r] = (mat[r][2] >> 27) & 0x7FFFFULL;
    }

    // Hard decisions and channel-LLR magnitudes in MRIB / LRB order.
    uint8_t y_mrb[OSD_K];
    float abs_mrb[OSD_K];
    uint64_t c0_lo = 0;
    uint64_t c0_hi = 0;
    for (int r = 0; r < OSD_K; ++r)
    {
        float v = channel_llr[order[r]];
        if (!isfinite(v))
            v = 0.0f;
        uint8_t bit = (v > 0.0f) ? 1 : 0;
        y_mrb[r] = bit;
        abs_mrb[r] = fabsf(v);
        if (bit)
        {
            c0_lo ^= g_lo[r];
            c0_hi ^= g_hi[r];
        }
    }

    float abs_lrb[OSD_M];
    uint64_t y_lrb_lo = 0;
    uint64_t y_lrb_hi = 0;
    for (int p = 0; p < OSD_M; ++p)
    {
        float v = channel_llr[order[OSD_K + p]];
        if (!isfinite(v))
            v = 0.0f;
        abs_lrb[p] = fabsf(v);
        if (v > 0.0f)
        {
            if (p < 64)
                y_lrb_lo |= 1ULL << p;
            else
                y_lrb_hi |= 1ULL << (p - 64);
        }
    }

    float lrb_lut[11][256];
    build_lrb_lut(abs_lrb, lrb_lut);

    uint64_t diff0_lo = c0_lo ^ y_lrb_lo;
    uint64_t diff0_hi = c0_hi ^ y_lrb_hi;

    // Order-0 candidate
    float best_d = lrb_discrepancy(lrb_lut, diff0_lo, diff0_hi);
    float second_d = 1e30f;
    int best_i = -1;
    int best_j = -1;
    bool track_second = (out_gap != NULL);

    // Order-1 search (least-reliable MRIB bits first to tighten bound early)
    if (osd_depth >= 1)
    {
        for (int i = OSD_K - 1; i >= 0; --i)
        {
            float di = abs_mrb[i];
            if (di >= (track_second ? second_d : best_d))
                continue;

            float d = di + lrb_discrepancy(lrb_lut, diff0_lo ^ g_lo[i], diff0_hi ^ g_hi[i]);
            if (d < best_d)
            {
                second_d = best_d;
                best_d = d;
                best_i = i;
                best_j = -1;
            }
            else if (track_second && d < second_d)
            {
                second_d = d;
            }
        }
    }

    // Order-2 search with branch-and-bound pruning
    if (osd_depth >= 2)
    {
        for (int i = OSD_K - 1; i >= 1; --i)
        {
            float di = abs_mrb[i];
            if (di >= (track_second ? second_d : best_d))
                continue;

            uint64_t m_lo_i = diff0_lo ^ g_lo[i];
            uint64_t m_hi_i = diff0_hi ^ g_hi[i];
            for (int j = i - 1; j >= 0; --j)
            {
                float dij = di + abs_mrb[j];
                if (dij >= (track_second ? second_d : best_d))
                    continue;

                float d = dij + lrb_discrepancy(lrb_lut, m_lo_i ^ g_lo[j], m_hi_i ^ g_hi[j]);
                if (d < best_d)
                {
                    second_d = best_d;
                    best_d = d;
                    best_i = i;
                    best_j = j;
                }
                else if (track_second && d < second_d)
                {
                    second_d = d;
                }
            }
        }
    }

    // Reconstruct the winning 174-bit codeword in original coordinates.
    uint64_t win_lo = c0_lo;
    uint64_t win_hi = c0_hi;
    if (best_i >= 0)
    {
        y_mrb[best_i] ^= 1u;
        win_lo ^= g_lo[best_i];
        win_hi ^= g_hi[best_i];
    }
    if (best_j >= 0)
    {
        y_mrb[best_j] ^= 1u;
        win_lo ^= g_lo[best_j];
        win_hi ^= g_hi[best_j];
    }

    int plain_sum = 0;
    for (int r = 0; r < OSD_K; ++r)
    {
        plain[order[r]] = y_mrb[r];
        plain_sum += y_mrb[r];
    }
    for (int p = 0; p < OSD_M; ++p)
    {
        uint8_t b = (p < 64) ? (uint8_t)((win_lo >> p) & 1ULL) : (uint8_t)((win_hi >> (p - 64)) & 1ULL);
        plain[order[OSD_K + p]] = b;
        plain_sum += b;
    }

    if (plain_sum == 0)
        return false; // Reject all-zero codeword

    uint64_t final_diff_lo = win_lo ^ y_lrb_lo;
    uint64_t final_diff_hi = win_hi ^ y_lrb_hi;
    int nhard = popcount64(final_diff_lo) + popcount64(final_diff_hi)
              + (best_i >= 0 ? 1 : 0) + (best_j >= 0 ? 1 : 0);

    if (out_d_ratio)
        *out_d_ratio = best_d / total_energy;
    if (out_gap)
        *out_gap = (second_d < 1e29f) ? ((second_d - best_d) / total_energy) : 1.0f;
    if (out_nhard)
        *out_nhard = nhard;

    return true;
}
