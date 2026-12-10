# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.

cmake_minimum_required(VERSION 3.13)
include($ENV{PICO_SDK_PATH}/pico_sdk_init.cmake)
project(rp_audit2 C CXX ASM)
pico_sdk_init()
add_executable(rp_audit2 rp_audit2.c)
target_link_libraries(rp_audit2 pico_stdlib hardware_i2c)
pico_enable_stdio_usb(rp_audit2 1)
pico_enable_stdio_uart(rp_audit2 1)
pico_add_extra_outputs(rp_audit2)
