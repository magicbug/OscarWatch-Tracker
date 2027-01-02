// Deterministic native unit and regression tests for oscarwatch_ft8:
// - nonstandard callsign unpack failure output initialization (message.c)
// - OSD-0 / OSD-1 / OSD-2 codeword recovery, nhard, d_ratio, and pivoted basis
// - fixed-seed deep-mode (OSD-2) pure-noise false-decode regression
// - FT4 deep-mode encode/decode roundtrip

#include <math.h>
#include <stdbool.h>
#include <stdint.h>
#include <stdio.h>
#include <stdlib.h>
#include <string.h>

#include "constants.h"
#include "encode.h"
#include "message.h"
#include "osd.h"
#include "oscarwatch_ft8.h"

static int check_ldpc_parity(const uint8_t codeword[FTX_LDPC_N])
{
    int errors = 0;
    for (int m = 0; m < FTX_LDPC_M; ++m)
    {
        uint8_t x = 0;
        for (int j = 0; j < kFTX_LDPC_Num_rows[m]; ++j)
            x ^= codeword[kFTX_LDPC_Nm[m][j] - 1];
        if (x != 0)
            ++errors;
    }
    return errors;
}

static int g_failures = 0;

#define CHECK(cond, msg)                                                           \
    do                                                                             \
    {                                                                              \
        if (!(cond))                                                               \
        {                                                                          \
            fprintf(stderr, "FAIL [%s:%d]: %s\n", __FILE__, __LINE__, (msg));      \
            ++g_failures;                                                          \
            return;                                                                \
        }                                                                          \
    } while (0)

static uint64_t splitmix64(uint64_t* state)
{
    uint64_t z = (*state += 0x9E3779B97F4A7C15ULL);
    z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9ULL;
    z = (z ^ (z >> 27)) * 0x94D049BB133111EBULL;
    return z ^ (z >> 31);
}

static double rng_uniform(uint64_t* state)
{
    // (0, 1] strictly positive for log()
    return ((double)(splitmix64(state) >> 11) + 1.0) * (1.0 / 9007199254740993.0);
}

static float rng_normal(uint64_t* state)
{
    double u1 = rng_uniform(state);
    double u2 = rng_uniform(state);
    return (float)(sqrt(-2.0 * log(u1)) * cos(6.2831853071795864769 * u2));
}

static void test_nonstd_unpack_error_initializes_outputs(void)
{
    for (int iflip = 0; iflip <= 1; ++iflip)
    {
        ftx_message_t msg;
        memset(&msg, 0, sizeof(msg));
        // i3 = 4 (FTX_MESSAGE_TYPE_NONSTD_CALL) in bits 74..76 -> payload[9] bits 5..3
        msg.payload[9] = (uint8_t)(4u << 3);
        // iflip in payload[8] bit 1; n58 remains 0 so unpack58 rejects it.
        msg.payload[8] = (uint8_t)(iflip << 1);

        char call_to[16], call_de[16], extra[16];
        memset(call_to, 0xAA, sizeof(call_to));
        memset(call_de, 0xAA, sizeof(call_de));
        memset(extra, 0xAA, sizeof(extra));
        ftx_field_t field_types[FTX_MAX_MESSAGE_FIELDS] = { FTX_FIELD_UNKNOWN, FTX_FIELD_UNKNOWN, FTX_FIELD_UNKNOWN };

        ftx_message_rc_t rc = ftx_message_decode_nonstd(&msg, NULL, call_to, call_de, extra, field_types);
        ftx_message_rc_t expected_rc = iflip ? FTX_MESSAGE_RC_ERROR_CALLSIGN1 : FTX_MESSAGE_RC_ERROR_CALLSIGN2;
        CHECK(rc == expected_rc, "nonstd n58=0 must return expected callsign error");
        CHECK(call_to[0] == '\0', "nonstd error must NUL-terminate call_to");
        CHECK(call_de[0] == '\0', "nonstd error must NUL-terminate call_de");
        CHECK(extra[0] == '\0', "nonstd error must NUL-terminate extra");

        // Also exercise ftx_message_decode(), which calls append_string() on fields even on error.
        char text[OW_FT8_MAX_MESSAGE_LEN];
        memset(text, 0x55, sizeof(text));
        ftx_message_offsets_t offsets;
        ftx_message_rc_t dec_rc = ftx_message_decode(&msg, NULL, text, &offsets);
        CHECK(dec_rc == expected_rc, "ftx_message_decode must propagate nonstd unpack error");
        CHECK(text[0] == ' ' && text[1] == '\0', "ftx_message_decode must not copy uninitialized stack bytes");
    }

    printf("PASS test_nonstd_unpack_error_initializes_outputs\n");
}

static void build_expected_codeword(const char* text, uint8_t expected[FTX_LDPC_N])
{
    ftx_message_t msg;
    ftx_message_init(&msg);
    ftx_message_rc_t rc = ftx_message_encode(&msg, NULL, text);
    if (rc != FTX_MESSAGE_RC_OK)
    {
        fprintf(stderr, "FAIL: ftx_message_encode('%s') returned %d\n", text, (int)rc);
        ++g_failures;
        return;
    }
    if (ftx_codeword_bits(1, msg.payload, expected) != 0)
    {
        fprintf(stderr, "FAIL: ftx_codeword_bits failed\n");
        ++g_failures;
        return;
    }
}

static void run_osd_case(
    const char* label,
    const uint8_t expected[FTX_LDPC_N],
    const float mag[FTX_LDPC_N],
    const int* flips,
    int n_flips,
    int required_depth)
{
    float llr[FTX_LDPC_N];
    float total_energy = 0.0f;
    for (int i = 0; i < FTX_LDPC_N; ++i)
    {
        llr[i] = expected[i] ? mag[i] : -mag[i];
        total_energy += mag[i];
    }

    float expected_disc = 0.0f;
    for (int f = 0; f < n_flips; ++f)
    {
        int idx = flips[f];
        llr[idx] = -llr[idx];
        expected_disc += mag[idx];
    }
    float expected_d_ratio = expected_disc / total_energy;

    // Lower depth (when required_depth > 0) must NOT recover the exact codeword.
    if (required_depth > 0)
    {
        uint8_t lower_plain[FTX_LDPC_N];
        float lower_d = 0.0f, lower_gap = 0.0f;
        int lower_nhard = 0;
        bool ok_lower = osd174_decode(llr, llr, required_depth - 1, lower_plain, &lower_d, &lower_gap, &lower_nhard);
        CHECK(!ok_lower || memcmp(lower_plain, expected, FTX_LDPC_N) != 0,
              "lower OSD order unexpectedly solved higher-order flip pattern");
    }

    uint8_t plain[FTX_LDPC_N];
    float d_ratio = -1.0f, gap = -1.0f;
    int nhard = -1;
    bool ok = osd174_decode(llr, llr, required_depth, plain, &d_ratio, &gap, &nhard);
    CHECK(ok, label);
    CHECK(memcmp(plain, expected, FTX_LDPC_N) == 0, "OSD codeword mismatch");
    CHECK(check_ldpc_parity(plain) == 0, "OSD output failed LDPC parity check");
    CHECK(nhard == n_flips, "OSD nhard mismatch");
    CHECK(fabsf(d_ratio - expected_d_ratio) < 1e-5f, "OSD d_ratio mismatch");
    CHECK(gap >= 0.0f, "OSD gap must be non-negative");
    if (required_depth > 0)
        CHECK(gap > 0.0f, "OSD gap should be positive when higher-order codeword beats order-0");

    printf("PASS %s (depth=%d nhard=%d d_ratio=%.5f gap=%.5f)\n",
           label, required_depth, nhard, d_ratio, gap);
}

static void test_osd_order_0_1_2_recovery(void)
{
    uint8_t expected[FTX_LDPC_N];
    build_expected_codeword("CQ G4DPZ IO82", expected);
    if (g_failures > 0)
        return;

    // 1) Systematic-first reliability: indices 0..90 form exact identity MRIB, 91..173 form LRB.
    float sys_mag[FTX_LDPC_N];
    for (int i = 0; i < FTX_LDPC_N; ++i)
        sys_mag[i] = 10.0f - 0.04f * (float)i;

    const int flips_ord0[] = { 95, 105, 115, 125, 135, 145, 155, 165 };
    run_osd_case("osd_order0_lrb_only", expected, sys_mag, flips_ord0, 8, 0);

    const int flips_ord1[] = { 50, 100, 120, 140, 160 };
    run_osd_case("osd_order1_one_mrib", expected, sys_mag, flips_ord1, 5, 1);

    const int flips_ord2[] = { 40, 70, 110, 130, 150 };
    run_osd_case("osd_order2_two_mrib", expected, sys_mag, flips_ord2, 5, 2);

    // 2) Reversed reliability: parity bits 91..173 have highest reliability, exercising full GF(2) pivoting.
    float rev_mag[FTX_LDPC_N];
    for (int i = 0; i < FTX_LDPC_N; ++i)
        rev_mag[i] = 2.0f + 0.04f * (float)i;

    // Bits 170 (parity, top-ranked) and 120 (parity, ranked in MRIB) require order-2 after pivoting;
    // bits 0, 1, 2 are lowest-reliability LRB bits.
    const int flips_pivoted_ord2[] = { 170, 120, 0, 1, 2 };
    run_osd_case("osd_order2_pivoted_basis", expected, rev_mag, flips_pivoted_ord2, 5, 2);
}

static void test_deep_pure_noise_regression(void)
{
    const int sample_rate = 12000;
    const int num_samples = 90000; // 7.5 s FT4 slot
    const int num_slots = 20;
    float* pcm = (float*)malloc((size_t)num_samples * sizeof(float));
    CHECK(pcm != NULL, "alloc noise slot");

    ow_ft8_clear_callsigns();
    int total_decodes = 0;
    for (int slot = 0; slot < num_slots; ++slot)
    {
        uint64_t rng = 0x517CC1B727220A95ULL ^ ((uint64_t)(slot + 1) * 0x9E3779B97F4A7C15ULL);
        for (int i = 0; i < num_samples; ++i)
            pcm[i] = 0.05f * rng_normal(&rng);

        ow_ft8_decode_t out[OW_FT8_MAX_DECODES];
        int n = ow_ft8_decode_pcm(pcm, num_samples, sample_rate, 1, 200.0f, 2800.0f, out, OW_FT8_MAX_DECODES, 1);
        if (n < 0)
        {
            free(pcm);
            CHECK(n >= 0, "deep pure-noise decode returned error");
        }
        total_decodes += n;
    }
    free(pcm);

    CHECK(total_decodes == 0, "deep pure-noise regression produced a false decode");
    printf("PASS test_deep_pure_noise_regression (%d deep FT4 noise slots, 0 false decodes)\n", num_slots);
}

static void test_ft4_deep_roundtrip(void)
{
    const int sample_rate = 12000;
    const int cap = sample_rate * 8;
    float* pcm = (float*)malloc((size_t)cap * sizeof(float));
    CHECK(pcm != NULL, "alloc roundtrip pcm");

    int count = 0;
    int enc_rc = ow_ft8_encode_pcm("CQ G4DPZ IO82", 1500.0f, 1, pcm, cap, sample_rate, &count);
    CHECK(enc_rc == 0 && count > 0, "FT4 encode failed");

    ow_ft8_decode_t out[OW_FT8_MAX_DECODES];
    int n = ow_ft8_decode_pcm(pcm, count, sample_rate, 1, 200.0f, 2800.0f, out, OW_FT8_MAX_DECODES, 1);
    free(pcm);

    CHECK(n >= 1, "FT4 deep decode returned no messages");
    bool matched = false;
    for (int i = 0; i < n; ++i)
    {
        if (strcmp(out[i].text, "CQ G4DPZ IO82") == 0)
            matched = true;
    }
    CHECK(matched, "FT4 deep decode text mismatch");
    printf("PASS test_ft4_deep_roundtrip\n");
}

int main(void)
{
    test_nonstd_unpack_error_initializes_outputs();
    test_osd_order_0_1_2_recovery();
    test_deep_pure_noise_regression();
    test_ft4_deep_roundtrip();

    if (g_failures > 0)
    {
        fprintf(stderr, "oscarwatch_ft8_tests: %d failure(s)\n", g_failures);
        return 1;
    }
    printf("ALL oscarwatch_ft8_tests PASSED\n");
    return 0;
}
