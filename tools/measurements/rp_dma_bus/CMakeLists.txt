# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.

cmake_minimum_required(VERSION 3.13)
include($ENV{PICO_SDK_PATH}/pico_sdk_init.cmake)
project(rp_dma_bus C CXX ASM)
pico_sdk_init()
add_executable(rp_dma_bus rp_dma_bus.c)
target_link_libraries(rp_dma_bus pico_stdlib pico_bootrom hardware_dma hardware_pio hardware_pwm hardware_adc hardware_i2c
    hardware_spi hardware_watchdog)
pico_enable_stdio_usb(rp_dma_bus 1)
pico_enable_stdio_uart(rp_dma_bus 1)
pico_add_extra_outputs(rp_dma_bus)
