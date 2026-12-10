# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.

cmake_minimum_required(VERSION 3.13)
include($ENV{PICO_SDK_PATH}/pico_sdk_init.cmake)
project(rp_audit C CXX ASM)
pico_sdk_init()
add_executable(rp_audit rp_audit.c)
pico_generate_pio_header(rp_audit ${CMAKE_CURRENT_LIST_DIR}/rp_audit.pio)
target_link_libraries(rp_audit pico_stdlib hardware_pwm hardware_pio hardware_flash hardware_uart)
pico_enable_stdio_usb(rp_audit 1)
pico_enable_stdio_uart(rp_audit 1)
pico_add_extra_outputs(rp_audit)
