/*
 * ESP-DSP's ESP32-S3 (_aes3) kernels, which use the PIE vector instructions, against ESP-DSP's ANSI C versions of the
 * same functions on the same data. Built by tools/build_esp_dsp_program.sh with ../start.S and ../link.ld; prints one
 * line per kernel.
 */
#include <reent.h>
#include <stddef.h>
#include <stdint.h>
#include <string.h>
#include "dsps_fft2r.h"
#include "dspi_dotprod.h"
#include "dsps_add.h"
#include "dsps_mul.h"
#include "dsps_fir.h"
#include "dsps_dotprod.h"

#define OUTPUT (*(volatile uint8_t *)0x60000000)

static void put_string(const char *s)
{
    while (*s) OUTPUT = (uint8_t)*s++;
}

static void put_decimal(int32_t value)
{
    char text[12];
    int n = 0;
    uint32_t magnitude = 0 > value ? 0u - (uint32_t)value : (uint32_t)value;
    do text[n++] = (char)('0' + magnitude % 10); while (0 != (magnitude /= 10));
    if (0 > value) OUTPUT = '-';
    while (n) OUTPUT = (uint8_t)text[--n];
}

static void report(const char *name, int mismatches, int count)
{
    put_string(name);
    put_string(": ");
    put_decimal(count);
    put_string(0 == mismatches ? " values match\n" : " values, mismatches: ");
    if (0 != mismatches) {
        put_decimal(mismatches);
        put_string("\n");
    }
}

/* A heap for memalign in dsps_fird_init_s16. */
static uint8_t heap[64 * 1024] __attribute__((aligned(16)));
static size_t heap_used;

void *_sbrk(ptrdiff_t increment)
{
    if (sizeof(heap) < heap_used + increment) return (void *)-1;
    void *block = heap + heap_used;
    heap_used += increment;
    return block;
}

/* Newlib's malloc asks for the reentrancy structure. */
struct _reent *__getreent(void)
{
    static struct _reent state;
    return &state;
}

/* The built-in 1024-point table of dsps_fft2r_init_fc32, which this program does not use (it passes a table). */
float *dsps_fft2r_w_table_fc32_1024;

static uint32_t seed = 12345;

static int16_t random16(void)
{
    seed = seed * 1103515245u + 12345u;
    return (int16_t)(seed >> 16);
}

#define FFT_SIZE 256
static int16_t table_sc16[FFT_SIZE] __attribute__((aligned(16)));
static float table_fc32[FFT_SIZE] __attribute__((aligned(16)));
static int16_t data_sc16[2][2 * FFT_SIZE] __attribute__((aligned(16)));
static float data_fc32[2][2 * FFT_SIZE] __attribute__((aligned(16)));

static void test_fft(void)
{
    dsps_fft2r_init_sc16(table_sc16, FFT_SIZE);
    for (int n = 0; 2 * FFT_SIZE > n; ++n) data_sc16[0][n] = data_sc16[1][n] = random16() >> 2;
    dsps_fft2r_sc16_ansi_(data_sc16[0], FFT_SIZE, dsps_fft_w_table_sc16);
    dsps_fft2r_sc16_aes3_(data_sc16[1], FFT_SIZE, dsps_fft_w_table_sc16);
    /* The two round differently; ESP-DSP's own test allows a difference of 16. */
    int mismatches = 0, worst = 0;
    for (int n = 0; 2 * FFT_SIZE > n; ++n) {
        int difference = data_sc16[0][n] - data_sc16[1][n];
        if (0 > difference) difference = -difference;
        if (worst < difference) worst = difference;
        mismatches += 16 < difference;
    }
    report("dsps_fft2r_sc16 (within 16)", mismatches, 2 * FFT_SIZE);
    put_string("dsps_fft2r_sc16 largest difference: ");
    put_decimal(worst);
    put_string("\n");

    dsps_fft2r_init_fc32(table_fc32, FFT_SIZE);
    for (int n = 0; 2 * FFT_SIZE > n; ++n) data_fc32[0][n] = data_fc32[1][n] = random16() / 1024.0f;
    dsps_fft2r_fc32_ansi_(data_fc32[0], FFT_SIZE, dsps_fft_w_table_fc32);
    dsps_fft2r_fc32_aes3_(data_fc32[1], FFT_SIZE, dsps_fft_w_table_fc32);
    mismatches = 0;
    for (int n = 0; 2 * FFT_SIZE > n; ++n) {
        float difference = data_fc32[0][n] - data_fc32[1][n];
        float magnitude = 0 > data_fc32[0][n] ? -data_fc32[0][n] : data_fc32[0][n];
        mismatches += 1e-4f * (1.0f + magnitude) < (0 > difference ? -difference : difference);
    }
    report("dsps_fft2r_fc32 (within 1e-4)", mismatches, 2 * FFT_SIZE);
}

#define LENGTH 128
static int16_t in1[LENGTH] __attribute__((aligned(16)));
static int16_t in2[LENGTH] __attribute__((aligned(16)));
static int16_t out[2][LENGTH] __attribute__((aligned(16)));

static void test_elementwise(void)
{
    /* Small enough that the sums do not overflow: the _aes3 addition saturates where the ANSI C one wraps. */
    for (int n = 0; LENGTH > n; ++n) {
        in1[n] = random16() >> 2;
        in2[n] = random16() >> 2;
    }
    int mismatches = 0;
    for (int shift = 0; 16 > shift; shift += 5) {
        dsps_add_s16_ansi(in1, in2, out[0], LENGTH, 1, 1, 1, shift);
        dsps_add_s16_aes3(in1, in2, out[1], LENGTH, 1, 1, 1, shift);
        for (int n = 0; LENGTH > n; ++n) mismatches += out[0][n] != out[1][n];
    }
    report("dsps_add_s16", mismatches, 4 * LENGTH);
    mismatches = 0;
    for (int shift = 0; 16 > shift; shift += 5) {
        dsps_mul_s16_ansi(in1, in2, out[0], LENGTH, 1, 1, 1, shift);
        dsps_mul_s16_aes3(in1, in2, out[1], LENGTH, 1, 1, 1, shift);
        for (int n = 0; LENGTH > n; ++n) mismatches += out[0][n] != out[1][n];
    }
    report("dsps_mul_s16", mismatches, 4 * LENGTH);
}

static int8_t bytes1[LENGTH] __attribute__((aligned(16)));
static int8_t bytes2[LENGTH] __attribute__((aligned(16)));
static float floats1[LENGTH] __attribute__((aligned(16)));
static float floats2[LENGTH] __attribute__((aligned(16)));

static void test_dot_products(void)
{
    for (int n = 0; LENGTH > n; ++n) {
        bytes1[n] = (int8_t)random16();
        bytes2[n] = (int8_t)random16();
        floats1[n] = random16() / 4096.0f;
        floats2[n] = random16() / 4096.0f;
    }
    int32_t dot[2];
    dsps_dp_s8_ansi(bytes1, bytes2, &dot[0], LENGTH);
    dsps_dp_s8_aes3(bytes1, bytes2, &dot[1], LENGTH);
    report("dsps_dp_s8", dot[0] != dot[1], 1);
    float dotf[2];
    dsps_dotprod_f32_ansi(floats1, floats2, &dotf[0], LENGTH);
    dsps_dotprod_f32_aes3(floats1, floats2, &dotf[1], LENGTH);
    float difference = dotf[0] - dotf[1];
    report("dsps_dotprod_f32 (within 1e-3)", 1e-3f < (0 > difference ? -difference : difference), 1);

    static int16_t image[16 * 16] __attribute__((aligned(16)));
    static int16_t filter[16 * 16] __attribute__((aligned(16)));
    for (int n = 0; 256 > n; ++n) {
        image[n] = random16() >> 4;
        filter[n] = random16() >> 4;
    }
    image2d_t in_image = { image, 1, 1, 16, 16, 16, 16 };
    image2d_t in_filter = { filter, 1, 1, 16, 16, 16, 16 };
    int mismatches = 0;
    for (int shift = 0; 16 > shift; shift += 3) {
        int16_t value[2];
        dspi_dotprod_s16_ansi(&in_image, &in_filter, &value[0], 16, 16, shift);
        dspi_dotprod_s16_aes3(&in_image, &in_filter, &value[1], 16, 16, shift);
        mismatches += value[0] != value[1];
    }
    report("dspi_dotprod_s16", mismatches, 6);
}

#define FIR_LENGTH 32
#define FIR_INPUT 256
static int16_t coeffs[2][FIR_LENGTH] __attribute__((aligned(16)));
static int16_t delay[2][FIR_LENGTH + 16] __attribute__((aligned(16)));
static int16_t fir_in[FIR_INPUT] __attribute__((aligned(16)));
static int16_t fir_out[2][FIR_INPUT] __attribute__((aligned(16)));

static void test_fir(void)
{
    for (int n = 0; FIR_LENGTH > n; ++n) coeffs[0][n] = coeffs[1][n] = random16() >> 1;
    for (int n = 0; FIR_INPUT > n; ++n) fir_in[n] = random16();
    /* The _aes3 version takes the coefficients in reverse order. */
    dsps_16_array_rev(coeffs[0], FIR_LENGTH);
    int mismatches = 0, count = 0;
    for (int decimation = 1; 4 >= decimation; decimation *= 2) {
        fir_s16_t fir[2];
        memset(delay, 0, sizeof delay);
        dsps_fird_init_s16(&fir[0], coeffs[0], delay[0], FIR_LENGTH, decimation, 0, 0);
        dsps_fird_init_s16(&fir[1], coeffs[1], delay[1], FIR_LENGTH, decimation, 0, 0);
        int32_t total0 = dsps_fird_s16_aes3(&fir[0], fir_in, fir_out[0], FIR_INPUT / decimation);
        int32_t total1 = dsps_fird_s16_ansi(&fir[1], fir_in, fir_out[1], FIR_INPUT / decimation);
        mismatches += total0 != total1;
        for (int n = 0; total1 > n; ++n) mismatches += fir_out[0][n] != fir_out[1][n];
        count += total1;
        dsps_fird_s16_aexx_free(&fir[0]);
        dsps_fird_s16_aexx_free(&fir[1]);
    }
    report("dsps_fird_s16", mismatches, count);
}

int main(void)
{
    /* start.S enables only the floating point coprocessor (0); PIE is coprocessor 3. */
    uint32_t enable = 0x9;
    __asm__ volatile("wsr %0, cpenable\n\trsync" : : "a"(enable));
    test_fft();
    test_elementwise();
    test_dot_products();
    test_fir();
    return 0;
}
