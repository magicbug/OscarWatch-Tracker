#ifndef _INCLUDE_OSD_H_
#define _INCLUDE_OSD_H_

#include <stdint.h>
#include <stdbool.h>

#ifdef __cplusplus
extern "C"
{
#endif

/// Clean-room bitpacked Ordered Statistics Decoder for the (174, 91) LDPC code.
///
/// @param[in]  channel_llr  174 channel LLRs (log(P(1)/P(0))), used for ML discrepancy scoring.
/// @param[in]  rank_llr     174 reliability LLRs (e.g. BP posterior or channel LLRs) used to order
///                          the 91 most-reliable independent basis (MRIB) columns. May alias channel_llr.
/// @param[in]  osd_depth    Maximum MRIB bit-flip order to search (0, 1, or 2).
/// @param[out] plain        Reconstructed 174-bit valid LDPC codeword (0/1 bytes).
/// @param[out] out_d_ratio  Normalized ML discrepancy (best_d / sum(|channel_llr|)), in [0, 1].
/// @param[out] out_gap      Normalized margin to second-best codeword ((second_d - best_d) / sum(|channel_llr|)).
/// @param[out] out_nhard    Total hard-decision bit differences vs channel_llr (0..174).
/// @return True when a non-zero codeword was found; caller still verifies CRC-14 and quality gates.
bool osd174_decode(
    const float channel_llr[174],
    const float rank_llr[174],
    int osd_depth,
    uint8_t plain[174],
    float* out_d_ratio,
    float* out_gap,
    int* out_nhard);

#ifdef __cplusplus
}
#endif

#endif // _INCLUDE_OSD_H_
