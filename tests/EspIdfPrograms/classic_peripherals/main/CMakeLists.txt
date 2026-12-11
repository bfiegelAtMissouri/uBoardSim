# SPDX-License-Identifier: MIT
# Copyright (c) 2026 Brian Fiegel.
idf_component_register(SRCS "periph_main.c"
                       PRIV_REQUIRES esp_adc mbedtls esp_timer
                       INCLUDE_DIRS "")
