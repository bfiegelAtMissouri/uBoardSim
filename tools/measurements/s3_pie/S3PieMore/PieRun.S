// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

#include "PieCases.h"

// void pie_run(State* state, void* instruction): loads the state, runs the instruction, and stores the state again. The layout is
// S3Pie.ino's.
    .section .text.pie_cases, "ax"
    .align 4
    .global pie_run
pie_run:
    entry a1, 48
    s32i a2, a1, 16
    mov a4, a2
    .irp q, q0, q1, q2, q3, q4, q5, q6, q7
    ee.vld.128.ip \q, a4, 16
    .endr
    .irp f, f0, f1, f2, f3, f4, f5, f6, f7, f8, f9, f10, f11, f12, f13, f14, f15
    lsip \f, a4, 4
    .endr
    .irp u, accx_0, accx_1, qacc_h_0, qacc_h_1, qacc_h_2, qacc_h_3, qacc_h_4, qacc_l_0, qacc_l_1, qacc_l_2, qacc_l_3, qacc_l_4, gpio_out, sar_byte, fft_bit_width, ua_state_0, ua_state_1, ua_state_2, ua_state_3
    l32i a5, a4, 0
    wur.\u a5
    addi a4, a4, 4
    .endr
    l32i a5, a4, 0
    wsr.sar a5
    addi a2, a4, 4
    l32i a4, a2, 0
    l32i a5, a2, 4
    l32i a6, a2, 8
    l32i a7, a2, 12
    l32i a8, a2, 16
    l32i a9, a2, 20
    l32i a10, a2, 24
    l32i a11, a2, 28
    l32i a12, a2, 32
    l32i a13, a2, 36
    l32i a14, a2, 40
    l32i a15, a2, 44
    jx a3
    .align 4
pie_finish:
    l32i a2, a1, 16
    addmi a2, a2, 256
    addi a2, a2, 16
    s32i a4, a2, 0
    s32i a5, a2, 4
    s32i a6, a2, 8
    s32i a7, a2, 12
    s32i a8, a2, 16
    s32i a9, a2, 20
    s32i a10, a2, 24
    s32i a11, a2, 28
    s32i a12, a2, 32
    s32i a13, a2, 36
    s32i a14, a2, 40
    s32i a15, a2, 44
    l32i a4, a1, 16
    .irp q, q0, q1, q2, q3, q4, q5, q6, q7
    ee.vst.128.ip \q, a4, 16
    .endr
    .irp f, f0, f1, f2, f3, f4, f5, f6, f7, f8, f9, f10, f11, f12, f13, f14, f15
    ssip \f, a4, 4
    .endr
    .irp u, accx_0, accx_1, qacc_h_0, qacc_h_1, qacc_h_2, qacc_h_3, qacc_h_4, qacc_l_0, qacc_l_1, qacc_l_2, qacc_l_3, qacc_l_4, gpio_out, sar_byte, fft_bit_width, ua_state_0, ua_state_1, ua_state_2, ua_state_3
    rur.\u a5
    s32i a5, a4, 0
    addi a4, a4, 4
    .endr
    rsr.sar a5
    s32i a5, a4, 0
    retw
