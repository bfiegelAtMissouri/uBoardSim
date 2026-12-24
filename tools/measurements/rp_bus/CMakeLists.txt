# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.

cmake_minimum_required(VERSION 3.13)
include($ENV{PICO_SDK_PATH}/pico_sdk_init.cmake)
project(rp_bus C CXX ASM)
pico_sdk_init()
add_executable(rp_bus rp_bus.c)
target_link_libraries(rp_bus pico_stdlib pico_bootrom hardware_pwm hardware_adc hardware_i2c hardware_rtc pico_multicore
    hardware_spi hardware_watchdog)
pico_enable_stdio_usb(rp_bus 1)
pico_enable_stdio_uart(rp_bus 1)
pico_add_extra_outputs(rp_bus)
