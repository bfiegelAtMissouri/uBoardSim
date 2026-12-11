# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.
cmake_minimum_required(VERSION 3.22)
include($ENV{IDF_PATH}/tools/cmake/project.cmake)
idf_build_set_property(MINIMAL_BUILD ON)
project(classic_peripherals)
