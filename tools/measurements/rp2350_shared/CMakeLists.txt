# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.

cmake_minimum_required(VERSION 3.13)
include($ENV{PICO_SDK_PATH}/pico_sdk_init.cmake)
project(rp2350_shared C CXX ASM)
pico_sdk_init()
add_executable(rp2350_shared rp2350_shared.c)
target_link_libraries(rp2350_shared pico_stdlib hardware_pio hardware_dma hardware_spi hardware_adc hardware_pwm)
pico_enable_stdio_usb(rp2350_shared 1)
pico_enable_stdio_uart(rp2350_shared 1)
pico_add_extra_outputs(rp2350_shared)
