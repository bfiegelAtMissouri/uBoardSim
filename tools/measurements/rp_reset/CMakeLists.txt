# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.

cmake_minimum_required(VERSION 3.13)
include($ENV{PICO_SDK_PATH}/pico_sdk_init.cmake)
project(rp_reset C CXX ASM)
pico_sdk_init()
add_executable(rp_reset rp_reset.c)
target_link_libraries(rp_reset pico_stdlib pico_multicore)
pico_enable_stdio_usb(rp_reset 1)
pico_enable_stdio_uart(rp_reset 0)
pico_add_extra_outputs(rp_reset)
