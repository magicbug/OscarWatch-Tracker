#ifndef _INCLUDE_DECODE_H_
#define _INCLUDE_DECODE_H_

#include <stdint.h>
#include <stdbool.h>

#include "constants.h"
#include "message.h"

#ifdef __cplusplus
extern "C"
{
#endif

typedef struct
{
    float mag;
    float phase;
} waterfall_cpx_t;

// #define WATERFALL_USE_PHASE

#ifdef WATERFALL_USE_PHASE
#define WF_ELEM_T          waterfall_cpx_t
#define WF_ELEM_MAG(x)     ((x).mag)
#define WF_ELEM_MAG_INT(x) (int)(2 * ((x).mag + 120.0f))
#elif defined(WATERFALL_USE_FLOAT)
// Unquantised dB for the likelihoods; the sync score keeps the 0.5 dB integer scale
#define WF_ELEM_T          float
#define WF_ELEM_MAG(x)     (x)
#define WF_ELEM_MAG_INT(x) (int)(2 * ((x) + 120.0f))
#else
#define WF_ELEM_T          uint8_t
#define WF_ELEM_MAG(x)     ((float)(x)*0.5f - 120.0f)
#define WF_ELEM_MAG_INT(x) (int)(x)
#endif

/// Input structure to ftx_find_sync() function. This structure describes stored waterfall data over the whole message slot.
/// Fields time_osr and freq_osr specify additional oversampling rate for time and frequency resolution.
/// If time_osr=1, FFT magnitude data is collected once for every symbol transmitted, i.e. every 1/6.25 = 0.16 seconds.
/// Values time_osr > 1 mean each symbol is further subdivided in time.
/// If freq_osr=1, each bin in the FFT magnitude data corresponds to 6.25 Hz, which is the tone spacing.
/// Values freq_osr > 1 mean the tone spacing is further subdivided by FFT analysis.
typedef struct
{
    int max_blocks;          ///< number of blocks (symbols) allocated in the mag array
    int num_blocks;          ///< number of blocks (symbols) stored in the mag array
    int num_bins;            ///< number of FFT bins in terms of 6.25 Hz
    int time_osr;            ///< number of time subdivisions
    int freq_osr;            ///< number of frequency subdivisions
    WF_ELEM_T* mag;          ///< FFT magnitudes stored as uint8_t[blocks][time_osr][freq_osr][num_bins]
    int block_stride;        ///< Helper value = time_osr * freq_osr * num_bins
    ftx_protocol_t protocol; ///< Indicate if using FT4 or FT8
} ftx_waterfall_t;

/// Output structure of ftx_find_sync() and input structure of ftx_decode().
/// Holds the position of potential start of a message in time and frequency.
typedef struct
{
    int16_t score;       ///< Candidate score (non-negative number; higher score means higher likelihood)
    int16_t time_offset; ///< Index of the time block
    int16_t freq_offset; ///< Index of the frequency bin
    uint8_t time_sub;    ///< Index of the time subdivision used
    uint8_t freq_sub;    ///< Index of the frequency subdivision used
    int8_t drift;        ///< Linear frequency slide across the whole message, in frequency subdivisions (0 = steady)
    uint8_t drift_floor; ///< Slide rounds down, not to nearest: the track then fits a signal half a subdivision below freq_sub
} ftx_candidate_t;

/// Where and how widely ftx_find_candidates_ex looks.
typedef struct
{
    int time_min;         ///< First time block offset tried
    int time_max;         ///< Time block offsets below this are tried
    const int8_t* drifts; ///< Drift hypotheses (see ftx_candidate_t.drift); NULL means steady only
    int num_drifts;
    int suppress_neighbours; ///< Keep one candidate per adjacent time/frequency subdivision cell
} ftx_search_t;

/// Structure that contains the status of various steps during decoding of a message
typedef struct
{
    float freq;
    float time;
    int ldpc_errors;         ///< Number of LDPC errors during decoding
    uint16_t crc_extracted;  ///< CRC value recovered from the message
    uint16_t crc_calculated; ///< CRC value calculated over the payload
    bool osd_used;           ///< True when recovered via Ordered Statistics Decoding fallback
} ftx_decode_status_t;

/// Localize top N candidates in frequency and time according to their sync strength (looking at Costas symbols)
/// We treat and organize the candidate list as a min-heap (empty initially).
/// @param[in] power Waterfall data collected during message slot
/// @param[in] sync_pattern Synchronization pattern
/// @param[in] num_candidates Number of maximum candidates (size of heap array)
/// @param[in,out] heap Array of ftx_candidate_t type entries (with num_candidates allocated entries)
/// @param[in] min_score Minimal score allowed for pruning unlikely candidates (can be zero for no effect)
/// @return Number of candidates filled in the heap
int ftx_find_candidates(const ftx_waterfall_t* power, int num_candidates, ftx_candidate_t heap[], int min_score);

/// As ftx_find_candidates, over a chosen time window and set of drift hypotheses.
/// @return Number of candidates, sorted by descending score
int ftx_find_candidates_ex(const ftx_waterfall_t* power, int num_candidates, ftx_candidate_t list[], int min_score, const ftx_search_t* search);

/// Default time block window searched by ftx_find_candidates for this protocol.
void ftx_default_time_window(ftx_protocol_t protocol, int* time_min, int* time_max);

/// Waterfall element offset of the lowest tone of symbol sym, following the candidate's drift.
/// @param[out] bin Frequency bin of that tone (may be NULL)
/// @return false when the symbol falls outside the captured time or frequency range
bool ftx_candidate_track(const ftx_waterfall_t* wf, const ftx_candidate_t* cand, int sym, int* offset, int* bin);

/// Attempt to decode a message candidate. Extracts the bit probabilities, runs LDPC decoder, checks CRC and unpacks the message in plain text.
/// @param[in] power Waterfall data collected during message slot
/// @param[in] cand Candidate to decode
/// @param[in] max_iterations Maximum allowed LDPC iterations (lower number means faster decode, but less precise)
/// @param[out] message ftx_message_t structure that will receive the decoded message
/// @param[out] status ftx_decode_status_t structure that will be filled with the status of various decoding steps
/// @return True if the decoding was successful, false otherwise (check status for details)
bool ftx_decode_candidate(const ftx_waterfall_t* power, const ftx_candidate_t* cand, int max_iterations, ftx_message_t* message, ftx_decode_status_t* status);

/// As ftx_decode_candidate, from bit likelihoods already taken with ftx_candidate_llr.
/// @param[in] wf Waterfall the likelihoods came from (for the protocol)
bool ftx_decode_candidate_llr(const ftx_waterfall_t* wf, const float* log174, int max_iterations, ftx_message_t* message, ftx_decode_status_t* status);

/// As ftx_decode_candidate_llr, with optional clean-room Ordered Statistics Decoding fallback
/// (osd_depth: 0 = BP only, 1 = Order-1, 2 = Order-2) when BP does not converge.
bool ftx_decode_candidate_llr_ex(const ftx_waterfall_t* wf, const float* log174, int max_iterations, int osd_depth, ftx_message_t* message, ftx_decode_status_t* status);

/// Normalized log(p(1)/p(0)) for each of the 174 codeword bits, decoder order.
void ftx_candidate_llr(const ftx_waterfall_t* wf, const ftx_candidate_t* cand, float* log174);

#ifdef __cplusplus
}
#endif

#endif // _INCLUDE_DECODE_H_
