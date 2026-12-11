#!/bin/sh
# Builds tests/XtensaPrograms/esp_dsp/pie_dsp.bin: pie_dsp.c with ESP-DSP's ESP32-S3 (_aes3) kernels, which use the
# PIE vector instructions, and their ANSI C versions, linked with ../start.S and ../link.ld into a RAM image loaded at
# 0x40000000. pie_dsp.expected is the program's output with every kernel matching (written from a run, and checked by
# hand against the program's comparisons).
#
# Usage: sh tools/build_esp_dsp_program.sh ESP_DSP ESP_IDF   (from the repository folder; ESP_DSP is a checkout of
# github.com/espressif/esp-dsp, tested at 84c1e1abdc8cac1e72d788c7a21c4cb5817b04c4; ESP_IDF is an ESP-IDF checkout,
# for components/xtensa's headers; needs xtensa-esp32s3-elf-gcc from Espressif's toolchain on the PATH)
set -e
DSP="$1/modules"
IDF="$2"
HERE="$(cd "$(dirname "$0")/.." && pwd)/tests/XtensaPrograms"
STUB="$(mktemp -d)"
trap 'rm -rf "$STUB"' EXIT
# The few ESP-IDF headers ESP-DSP's sources include, reduced to what they use here.
cat > "$STUB/sdkconfig.h" <<'H'
#define CONFIG_IDF_TARGET_ESP32S3 1
#define CONFIG_DSP_OPTIMIZED 1
#define CONFIG_DSP_OPTIMIZATION 1
#define CONFIG_DSP_MAX_FFT_SIZE 4096
H
cat > "$STUB/esp_err.h" <<'H'
#pragma once
#ifndef __ASSEMBLER__
#include <stddef.h>
#endif
typedef int esp_err_t;
#define ESP_OK 0
#define ESP_FAIL -1
#define ESP_ERR_INVALID_ARG 0x102
#define ESP_ERR_NO_MEM 0x101
H
cat > "$STUB/esp_idf_version.h" <<'H'
#pragma once
#define ESP_IDF_VERSION_VAL(major, minor, patch) ((major << 16) | (minor << 8) | (patch))
#define ESP_IDF_VERSION ESP_IDF_VERSION_VAL(5, 5, 0)
H
printf '#pragma once\n' > "$STUB/esp_cpu.h"
printf '#pragma once\n#define IRAM_ATTR\n#define DRAM_ATTR\n' > "$STUB/esp_attr.h"
printf '#pragma once\n#define ESP_LOGE(...)\n#define ESP_LOGW(...)\n#define ESP_LOGI(...)\n#define ESP_LOGD(...)\n' \
    > "$STUB/esp_log.h"
INCLUDES="-I$STUB -I$IDF/components/xtensa/esp32s3/include -I$IDF/components/xtensa/include"
for folder in $(find "$DSP" -type d -name include); do INCLUDES="$INCLUDES -I$folder"; done
SOURCES="
    $DSP/fft/fixed/dsps_fft2r_sc16_aes3.S $DSP/fft/fixed/dsps_fft2r_sc16_ansi.c
    $DSP/fft/float/dsps_fft2r_fc32_aes3_.S $DSP/fft/float/dsps_fft2r_fc32_ansi.c
    $DSP/fft/float/dsps_bit_rev_lookup_fc32_aes3.S $DSP/fft/float/dsps_fft2r_bitrev_tables_fc32.c
    $DSP/dotprod/fixed/dspi_dotprod_s16_aes3.S $DSP/dotprod/fixed/dspi_dotprod_s16_ansi.c
    $DSP/dotprod/fixed/dsps_dp_s8_aes3.S $DSP/dotprod/fixed/dsps_dp_s8_ansi.c
    $DSP/dotprod/float/dsps_dotprod_f32_aes3.S $DSP/dotprod/float/dsps_dotprod_f32_ae32.S
    $DSP/dotprod/float/dsps_dotprod_f32_ansi.c
    $DSP/math/add/fixed/dsps_add_s16_aes3.S $DSP/math/add/fixed/dsps_add_s16_ansi.c
    $DSP/math/mul/fixed/dsps_mul_s16_aes3.S $DSP/math/mul/fixed/dsps_mul_s16_ansi.c
    $DSP/fir/fixed/dsps_fird_s16_aes3.S $DSP/fir/fixed/dsps_fird_s16_ansi.c $DSP/fir/fixed/dsps_fird_init_s16.c
    $DSP/common/misc/dsps_pwroftwo.cpp"
xtensa-esp32s3-elf-gcc -O2 -nostartfiles -T "$HERE/link.ld" -Wa,--text-section-literals $INCLUDES \
    -o /tmp/pie_dsp.elf "$HERE/start.S" "$HERE/esp_dsp/pie_dsp.c" $SOURCES -lm -lgcc
xtensa-esp32s3-elf-objcopy -O binary /tmp/pie_dsp.elf "$HERE/esp_dsp/pie_dsp.bin"
