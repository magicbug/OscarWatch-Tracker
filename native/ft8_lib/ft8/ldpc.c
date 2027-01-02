//
// LDPC decoder for FT8.
//
// given a 174-bit codeword as an array of log-likelihood of zero,
// return a 174-bit corrected codeword, or zero-length array.
// last 87 bits are the (systematic) plain-text.
// this is an implementation of the sum-product algorithm
// from Sarah Johnson's Iterative Error Correction book.
// codeword[i] = log ( P(x=0) / P(x=1) )
//

#include "ldpc.h"
#include "constants.h"

#include <stdio.h>
#include <math.h>
#include <stdlib.h>
#include <stdbool.h>
#include <string.h>

static int ldpc_check(uint8_t codeword[]);
static float fast_tanh(float x);
static float fast_atanh(float x);

// Reverse edge index: for check m and edge k (0..Num_rows[m]-1), gives the slot j in 0..2
// where kFTX_LDPC_Mn[n][j] - 1 == m (with n = kFTX_LDPC_Nm[m][k] - 1).
static const uint8_t kNmToMnIdx[FTX_LDPC_M][7] = {
    {0,0,0,0,0,0,0}, {0,0,0,0,0,0,0}, {0,0,0,0,0,0,0}, {0,0,0,0,1,0,0},
    {0,0,0,0,1,2,0}, {1,1,0,0,0,0,0}, {1,0,0,0,0,0,0}, {0,0,0,0,0,1,0},
    {0,0,0,0,1,1,0}, {0,0,1,0,0,1,0}, {0,0,0,0,0,0,0}, {0,0,0,0,0,0,0},
    {1,0,0,0,0,0,0}, {0,0,0,0,1,0,0}, {0,0,1,0,1,0,0}, {0,1,0,1,2,0,0},
    {0,0,0,0,0,0,0}, {0,1,0,0,0,0,1}, {1,0,0,0,0,0,0}, {0,0,1,0,0,0,0},
    {2,0,1,0,0,1,0}, {0,1,0,0,0,1,1}, {0,1,0,1,0,0,0}, {0,0,1,1,1,0,0},
    {0,0,1,1,0,1,0}, {0,1,1,1,0,1,1}, {0,1,0,0,0,0,0}, {1,1,1,1,0,1,0},
    {0,1,0,0,1,1,0}, {1,1,2,1,1,0,1}, {1,2,1,1,0,2,0}, {1,1,1,1,0,1,0},
    {0,1,0,0,1,0,0}, {2,1,1,1,0,0,0}, {1,0,1,0,1,1,0}, {1,0,1,1,1,0,0},
    {1,0,2,2,2,1,0}, {1,0,1,0,1,1,0}, {1,0,1,1,1,1,1}, {2,2,1,1,1,0,0},
    {1,0,1,2,1,0,0}, {2,1,0,0,1,0,0}, {2,0,2,2,1,1,0}, {1,0,1,2,1,1,0},
    {1,2,1,0,0,1,0}, {0,1,0,1,1,0,1}, {2,0,2,1,2,2,0}, {2,1,2,1,1,2,0},
    {1,1,2,1,0,1,0}, {1,1,2,1,1,2,0}, {1,0,2,2,2,2,1}, {1,1,1,1,2,2,0},
    {1,1,2,2,2,1,0}, {2,2,0,1,1,2,0}, {0,1,2,1,2,1,2}, {1,1,2,2,0,1,0},
    {1,1,2,2,2,2,0}, {1,2,2,2,2,2,0}, {2,2,2,0,2,1,0}, {2,2,1,1,1,1,1},
    {2,2,1,2,2,2,0}, {2,2,1,2,2,2,0}, {1,2,1,2,2,2,0}, {1,2,2,2,1,1,2},
    {2,1,2,2,2,1,0}, {2,2,1,2,1,2,0}, {1,2,2,2,1,1,0}, {1,2,1,2,1,2,2},
    {2,2,2,1,2,1,1}, {2,1,2,2,2,2,0}, {1,2,1,1,2,2,0}, {2,2,2,2,2,2,1},
    {2,2,2,2,2,2,0}, {1,2,2,2,2,2,0}, {2,2,2,1,2,1,0}, {2,2,2,2,1,2,0},
    {2,2,2,2,2,2,0}, {2,2,2,2,2,2,0}, {2,2,2,2,2,2,0}, {2,2,2,2,2,2,2},
    {2,1,2,2,2,2,0}, {2,2,2,2,2,2,0}, {2,2,2,2,2,2,0},
};

// codeword is 174 log-likelihoods.
// plain is a return value, 174 ints, to be 0 or 1.
// max_iters is how hard to try.
// ok == 87 means success.
void ldpc_decode(float codeword[], int max_iters, uint8_t plain[], int* ok)
{
    float m[FTX_LDPC_M][FTX_LDPC_N]; // ~60 kB
    float e[FTX_LDPC_M][FTX_LDPC_N]; // ~60 kB
    int min_errors = FTX_LDPC_M;

    for (int j = 0; j < FTX_LDPC_M; j++)
    {
        for (int i = 0; i < FTX_LDPC_N; i++)
        {
            m[j][i] = codeword[i];
            e[j][i] = 0.0f;
        }
    }

    for (int iter = 0; iter < max_iters; iter++)
    {
        for (int j = 0; j < FTX_LDPC_M; j++)
        {
            for (int ii1 = 0; ii1 < kFTX_LDPC_Num_rows[j]; ii1++)
            {
                int i1 = kFTX_LDPC_Nm[j][ii1] - 1;
                float a = 1.0f;
                for (int ii2 = 0; ii2 < kFTX_LDPC_Num_rows[j]; ii2++)
                {
                    int i2 = kFTX_LDPC_Nm[j][ii2] - 1;
                    if (i2 != i1)
                    {
                        a *= fast_tanh(-m[j][i2] / 2.0f);
                    }
                }
                e[j][i1] = -2.0f * fast_atanh(a);
            }
        }

        for (int i = 0; i < FTX_LDPC_N; i++)
        {
            float l = codeword[i];
            for (int j = 0; j < 3; j++)
                l += e[kFTX_LDPC_Mn[i][j] - 1][i];
            plain[i] = (l > 0) ? 1 : 0;
        }

        int errors = ldpc_check(plain);

        if (errors < min_errors)
        {
            // Update the current best result
            min_errors = errors;

            if (errors == 0)
            {
                break; // Found a perfect answer
            }
        }

        for (int i = 0; i < FTX_LDPC_N; i++)
        {
            for (int ji1 = 0; ji1 < 3; ji1++)
            {
                int j1 = kFTX_LDPC_Mn[i][ji1] - 1;
                float l = codeword[i];
                for (int ji2 = 0; ji2 < 3; ji2++)
                {
                    if (ji1 != ji2)
                    {
                        int j2 = kFTX_LDPC_Mn[i][ji2] - 1;
                        l += e[j2][i];
                    }
                }
                m[j1][i] = l;
            }
        }
    }

    *ok = min_errors;
}

//
// does a 174-bit codeword pass the FT8's LDPC parity checks?
// returns the number of parity errors.
// 0 means total success.
//
static int ldpc_check(uint8_t codeword[])
{
    int errors = 0;

    for (int m = 0; m < FTX_LDPC_M; ++m)
    {
        uint8_t x = 0;
        for (int i = 0; i < kFTX_LDPC_Num_rows[m]; ++i)
        {
            x ^= codeword[kFTX_LDPC_Nm[m][i] - 1];
        }
        if (x != 0)
        {
            ++errors;
        }
    }
    return errors;
}

void bp_decode(const float codeword[], int max_iters, uint8_t plain[], int* ok)
{
    bp_decode_soft(codeword, max_iters, plain, NULL, ok);
}

void bp_decode_soft(const float codeword[], int max_iters, uint8_t plain[], float post_llr[], int* ok)
{
    float tov[FTX_LDPC_N][3];
    float total[FTX_LDPC_N];
    float sum_llr[FTX_LDPC_N];
    int iters_accum = 0;

    int min_errors = FTX_LDPC_M;

    // Initialize edge messages and running variable totals
    memset(tov, 0, sizeof(tov));
    memcpy(total, codeword, sizeof(total));
    if (post_llr)
    {
        memset(sum_llr, 0, sizeof(sum_llr));
        memcpy(post_llr, codeword, sizeof(total));
    }

    for (int iter = 0; iter < max_iters; ++iter)
    {
        // Hard decision from current variable-node posterior LLRs
        int plain_sum = 0;
        for (int n = 0; n < FTX_LDPC_N; ++n)
        {
            uint8_t b = (total[n] > 0.0f) ? 1 : 0;
            plain[n] = b;
            plain_sum += b;
        }

        if (plain_sum == 0)
        {
            // Message converged to all-zeros, which is prohibited
            break;
        }

        int errors = ldpc_check(plain);
        if (errors < min_errors)
        {
            min_errors = errors;
            if (errors == 0)
            {
                if (post_llr)
                    memcpy(post_llr, total, sizeof(total));
                break;
            }
        }

        // Accumulate posterior LLRs across BP iterations for OSD reliability ranking
        if (post_llr)
        {
            for (int n = 0; n < FTX_LDPC_N; ++n)
                sum_llr[n] += total[n];
            ++iters_accum;
        }

        // Prefix/suffix check-node update: one pass per check row instead of O(d^2)
        for (int m = 0; m < FTX_LDPC_M; ++m)
        {
            int rows = kFTX_LDPC_Num_rows[m];
            const uint8_t* nm_row = kFTX_LDPC_Nm[m];
            const uint8_t* slot_row = kNmToMnIdx[m];
            float x[7];
            float pref[7];

            for (int k = 0; k < rows; ++k)
            {
                int n = nm_row[k] - 1;
                float tnm = total[n] - tov[n][slot_row[k]];
                x[k] = fast_tanh(-0.5f * tnm);
            }

            pref[0] = 1.0f;
            for (int k = 1; k < rows; ++k)
                pref[k] = pref[k - 1] * x[k - 1];

            float suf = 1.0f;
            for (int k = rows - 1; k >= 0; --k)
            {
                int n = nm_row[k] - 1;
                tov[n][slot_row[k]] = -2.0f * fast_atanh(pref[k] * suf);
                suf *= x[k];
            }
        }

        // Refresh variable-node posterior totals for next iteration
        for (int n = 0; n < FTX_LDPC_N; ++n)
            total[n] = codeword[n] + tov[n][0] + tov[n][1] + tov[n][2];
    }

    if (post_llr && min_errors > 0 && iters_accum > 0)
    {
        float inv = 1.0f / (float)iters_accum;
        for (int n = 0; n < FTX_LDPC_N; ++n)
            post_llr[n] = sum_llr[n] * inv;
    }

    *ok = min_errors;
}

// Normalised min-sum: the check node sends the smallest other input magnitude,
// scaled down because that overstates the sum-product answer. No tanh/atanh.
void bp_decode_minsum(const float codeword[], int max_iters, float scale, uint8_t plain[], int* ok)
{
    float tov[FTX_LDPC_N][3];
    float toc[FTX_LDPC_M][7];

    int min_errors = FTX_LDPC_M;

    for (int n = 0; n < FTX_LDPC_N; ++n)
    {
        tov[n][0] = tov[n][1] = tov[n][2] = 0;
    }

    for (int iter = 0; iter < max_iters; ++iter)
    {
        int plain_sum = 0;
        for (int n = 0; n < FTX_LDPC_N; ++n)
        {
            plain[n] = ((codeword[n] + tov[n][0] + tov[n][1] + tov[n][2]) > 0) ? 1 : 0;
            plain_sum += plain[n];
        }

        if (plain_sum == 0)
        {
            // message converged to all-zeros, which is prohibited
            break;
        }

        int errors = ldpc_check(plain);
        if (errors < min_errors)
        {
            min_errors = errors;
            if (errors == 0)
            {
                break;
            }
        }

        // Bits to checks, same as bp_decode but without the tanh
        for (int m = 0; m < FTX_LDPC_M; ++m)
        {
            for (int n_idx = 0; n_idx < kFTX_LDPC_Num_rows[m]; ++n_idx)
            {
                int n = kFTX_LDPC_Nm[m][n_idx] - 1;
                float Tnm = codeword[n];
                for (int m_idx = 0; m_idx < 3; ++m_idx)
                {
                    if ((kFTX_LDPC_Mn[n][m_idx] - 1) != m)
                    {
                        Tnm += tov[n][m_idx];
                    }
                }
                toc[m][n_idx] = Tnm;
            }
        }

        // Checks to bits. With LLR = log(P1/P0), the sum-product output
        // -2*atanh(prod tanh(-T/2)) becomes -(-1)^d * prod sign(T) * min|T|
        // over the d other inputs.
        for (int m = 0; m < FTX_LDPC_M; ++m)
        {
            int rows = kFTX_LDPC_Num_rows[m];
            float min1 = 1e30f, min2 = 1e30f;
            int min1_idx = -1;
            int negatives = 0;
            for (int n_idx = 0; n_idx < rows; ++n_idx)
            {
                float t = toc[m][n_idx];
                float a = fabsf(t);
                if (t < 0)
                    ++negatives;
                if (a < min1)
                {
                    min2 = min1;
                    min1 = a;
                    min1_idx = n_idx;
                }
                else if (a < min2)
                {
                    min2 = a;
                }
            }

            for (int n_idx = 0; n_idx < rows; ++n_idx)
            {
                float t = toc[m][n_idx];
                int others_negative = negatives - ((t < 0) ? 1 : 0);
                // -(-1)^d * prod sign(others) is negative when d + others_negative
                // is even; with d = rows - 1 that is rows + others_negative odd
                int flip = (rows + others_negative) & 1;
                float mag = scale * ((n_idx == min1_idx) ? min2 : min1);
                float out = flip ? -mag : mag;

                int n = kFTX_LDPC_Nm[m][n_idx] - 1;
                for (int m_idx = 0; m_idx < 3; ++m_idx)
                {
                    if ((kFTX_LDPC_Mn[n][m_idx] - 1) == m)
                    {
                        tov[n][m_idx] = out;
                        break;
                    }
                }
            }
        }
    }

    *ok = min_errors;
}

// Ideas for approximating tanh/atanh:
// * https://varietyofsound.wordpress.com/2011/02/14/efficient-tanh-computation-using-lamberts-continued-fraction/
// * http://functions.wolfram.com/ElementaryFunctions/ArcTanh/10/0001/
// * https://mathr.co.uk/blog/2017-09-06_approximating_hyperbolic_tangent.html
// * https://math.stackexchange.com/a/446411

static float fast_tanh(float x)
{
    if (x < -4.97f)
    {
        return -1.0f;
    }
    if (x > 4.97f)
    {
        return 1.0f;
    }
    float x2 = x * x;
    // float a = x * (135135.0f + x2 * (17325.0f + x2 * (378.0f + x2)));
    // float b = 135135.0f + x2 * (62370.0f + x2 * (3150.0f + x2 * 28.0f));
    // float a = x * (10395.0f + x2 * (1260.0f + x2 * 21.0f));
    // float b = 10395.0f + x2 * (4725.0f + x2 * (210.0f + x2));
    float a = x * (945.0f + x2 * (105.0f + x2));
    float b = 945.0f + x2 * (420.0f + x2 * 15.0f);
    return a / b;
}

static float fast_atanh(float x)
{
    float x2 = x * x;
    // float a = x * (-15015.0f + x2 * (19250.0f + x2 * (-5943.0f + x2 * 256.0f)));
    // float b = (-15015.0f + x2 * (24255.0f + x2 * (-11025.0f + x2 * 1225.0f)));
    // float a = x * (-1155.0f + x2 * (1190.0f + x2 * -231.0f));
    // float b = (-1155.0f + x2 * (1575.0f + x2 * (-525.0f + x2 * 25.0f)));
    float a = x * (945.0f + x2 * (-735.0f + x2 * 64.0f));
    float b = (945.0f + x2 * (-1050.0f + x2 * 225.0f));
    return a / b;
}
