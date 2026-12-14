# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.

idf_component_register(SRCS "c3_audit.c"
                       PRIV_REQUIRES esp_driver_gpio esp_driver_ledc esp_timer esp_hw_support
                       INCLUDE_DIRS "")
