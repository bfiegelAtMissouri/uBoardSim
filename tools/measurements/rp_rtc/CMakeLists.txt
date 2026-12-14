# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.

cmake_minimum_required(VERSION 3.13)
include($ENV{PICO_SDK_PATH}/pico_sdk_init.cmake)
project(rp_rtc C CXX ASM)
pico_sdk_init()
add_executable(rp_rtc rp_rtc.c)
target_link_libraries(rp_rtc pico_stdlib)
pico_enable_stdio_usb(rp_rtc 1)
pico_enable_stdio_uart(rp_rtc 1)
pico_add_extra_outputs(rp_rtc)
