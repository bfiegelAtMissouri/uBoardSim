# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.

cmake_minimum_required(VERSION 3.13)
include($ENV{PICO_SDK_PATH}/pico_sdk_init.cmake)
project(rp_contention C CXX ASM)
pico_sdk_init()
add_executable(rp_contention rp_contention.c)
target_link_libraries(rp_contention pico_stdlib pico_bootrom hardware_exception hardware_irq hardware_pio hardware_pwm hardware_flash pico_multicore
    hardware_timer hardware_watchdog)
pico_enable_stdio_usb(rp_contention 1)
pico_enable_stdio_uart(rp_contention 1)
pico_add_extra_outputs(rp_contention)
