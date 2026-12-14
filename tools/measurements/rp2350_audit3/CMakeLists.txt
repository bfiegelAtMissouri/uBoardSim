# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.

cmake_minimum_required(VERSION 3.13)
include($ENV{PICO_SDK_PATH}/pico_sdk_init.cmake)
project(rp2350_audit3 C CXX ASM)
pico_sdk_init()
add_executable(rp2350_audit3 rp2350_audit3.c)
target_link_libraries(rp2350_audit3 pico_stdlib pico_aon_timer pico_sha256 pico_unique_id hardware_powman hardware_resets)
pico_enable_stdio_usb(rp2350_audit3 1)
pico_enable_stdio_uart(rp2350_audit3 1)
pico_add_extra_outputs(rp2350_audit3)
