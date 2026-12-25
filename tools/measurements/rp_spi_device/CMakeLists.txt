# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.

cmake_minimum_required(VERSION 3.13)
include($ENV{PICO_SDK_PATH}/pico_sdk_init.cmake)
project(rp_spi_device C CXX ASM)
pico_sdk_init()
add_executable(rp_spi_device rp_spi_device.c)
target_link_libraries(rp_spi_device pico_stdlib pico_bootrom hardware_spi hardware_resets
    hardware_timer hardware_watchdog)
pico_enable_stdio_usb(rp_spi_device 1)
pico_enable_stdio_uart(rp_spi_device 1)
pico_add_extra_outputs(rp_spi_device)
