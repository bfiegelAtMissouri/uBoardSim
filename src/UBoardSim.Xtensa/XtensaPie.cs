// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

namespace UBoardSim.Xtensa;

/// <summary>The instructions of the ESP32-S3's Processor Instruction Extensions (PIE, ESP32-S3 Technical Reference
/// Manual chapter 1): the EE instructions of section 1.8 and the compiler's LD.QR, ST.QR, and MV.QR.</summary>
public enum PieOp
{
    ANDQ, BITREV, CLR_BIT_GPIO_OUT, CMUL_S16, CMUL_S16_LD_INCP, CMUL_S16_ST_INCP, FFT_AMS_S16_LD_INCP,
    FFT_AMS_S16_LD_INCP_UAUP, FFT_AMS_S16_LD_R32_DECP, FFT_AMS_S16_ST_INCP, FFT_CMUL_S16_LD_XP, FFT_CMUL_S16_ST_XP,
    FFT_R2BF_S16, FFT_R2BF_S16_ST_INCP, FFT_VST_R32_DECP, GET_GPIO_IN, LD_128_USAR_IP, LD_128_USAR_XP, LD_ACCX_IP,
    LD_QACC_H_H_32_IP, LD_QACC_H_L_128_IP, LD_QACC_L_H_32_IP, LD_QACC_L_L_128_IP, LD_UA_STATE_IP, LDF_128_IP,
    LDF_128_XP, LDF_64_IP, LDF_64_XP, LDQA_S16_128_IP, LDQA_S16_128_XP, LDQA_S8_128_IP, LDQA_S8_128_XP, LDQA_U16_128_IP,
    LDQA_U16_128_XP, LDQA_U8_128_IP, LDQA_U8_128_XP, LDXQ_32, MOV_S16_QACC, MOV_S8_QACC, MOV_U16_QACC, MOV_U8_QACC,
    MOVI_32_A, MOVI_32_Q, NOTQ, ORQ, SET_BIT_GPIO_OUT, SLCI_2Q, SLCXXP_2Q, SRC_Q, SRC_Q_LD_IP, SRC_Q_LD_XP, SRC_Q_QUP,
    SRCI_2Q, SRCMB_S16_QACC, SRCMB_S8_QACC, SRCQ_128_ST_INCP, SRCXXP_2Q, SRS_ACCX, ST_ACCX_IP, ST_QACC_H_H_32_IP,
    ST_QACC_H_L_128_IP, ST_QACC_L_H_32_IP, ST_QACC_L_L_128_IP, ST_UA_STATE_IP, STF_128_IP, STF_128_XP, STF_64_IP,
    STF_64_XP, STXQ_32, VADDS_S16, VADDS_S16_LD_INCP, VADDS_S16_ST_INCP, VADDS_S32, VADDS_S32_LD_INCP,
    VADDS_S32_ST_INCP, VADDS_S8, VADDS_S8_LD_INCP, VADDS_S8_ST_INCP, VCMP_EQ_S16, VCMP_EQ_S32, VCMP_EQ_S8, VCMP_GT_S16,
    VCMP_GT_S32, VCMP_GT_S8, VCMP_LT_S16, VCMP_LT_S32, VCMP_LT_S8, VLD_128_IP, VLD_128_XP, VLD_H_64_IP, VLD_H_64_XP,
    VLD_L_64_IP, VLD_L_64_XP, VLDBC_16, VLDBC_16_IP, VLDBC_16_XP, VLDBC_32, VLDBC_32_IP, VLDBC_32_XP, VLDBC_8,
    VLDBC_8_IP, VLDBC_8_XP, VLDHBC_16_INCP, VMAX_S16, VMAX_S16_LD_INCP, VMAX_S16_ST_INCP, VMAX_S32, VMAX_S32_LD_INCP,
    VMAX_S32_ST_INCP, VMAX_S8, VMAX_S8_LD_INCP, VMAX_S8_ST_INCP, VMIN_S16, VMIN_S16_LD_INCP, VMIN_S16_ST_INCP, VMIN_S32,
    VMIN_S32_LD_INCP, VMIN_S32_ST_INCP, VMIN_S8, VMIN_S8_LD_INCP, VMIN_S8_ST_INCP, VMUL_S16, VMUL_S16_LD_INCP,
    VMUL_S16_ST_INCP, VMUL_S8, VMUL_S8_LD_INCP, VMUL_S8_ST_INCP, VMUL_U16, VMUL_U16_LD_INCP, VMUL_U16_ST_INCP, VMUL_U8,
    VMUL_U8_LD_INCP, VMUL_U8_ST_INCP, VMULAS_S16_ACCX, VMULAS_S16_ACCX_LD_IP, VMULAS_S16_ACCX_LD_IP_QUP,
    VMULAS_S16_ACCX_LD_XP, VMULAS_S16_ACCX_LD_XP_QUP, VMULAS_S16_QACC, VMULAS_S16_QACC_LD_IP, VMULAS_S16_QACC_LD_IP_QUP,
    VMULAS_S16_QACC_LD_XP, VMULAS_S16_QACC_LD_XP_QUP, VMULAS_S16_QACC_LDBC_INCP, VMULAS_S16_QACC_LDBC_INCP_QUP,
    VMULAS_S8_ACCX, VMULAS_S8_ACCX_LD_IP, VMULAS_S8_ACCX_LD_IP_QUP, VMULAS_S8_ACCX_LD_XP, VMULAS_S8_ACCX_LD_XP_QUP,
    VMULAS_S8_QACC, VMULAS_S8_QACC_LD_IP, VMULAS_S8_QACC_LD_IP_QUP, VMULAS_S8_QACC_LD_XP, VMULAS_S8_QACC_LD_XP_QUP,
    VMULAS_S8_QACC_LDBC_INCP, VMULAS_S8_QACC_LDBC_INCP_QUP, VMULAS_U16_ACCX, VMULAS_U16_ACCX_LD_IP,
    VMULAS_U16_ACCX_LD_IP_QUP, VMULAS_U16_ACCX_LD_XP, VMULAS_U16_ACCX_LD_XP_QUP, VMULAS_U16_QACC, VMULAS_U16_QACC_LD_IP,
    VMULAS_U16_QACC_LD_IP_QUP, VMULAS_U16_QACC_LD_XP, VMULAS_U16_QACC_LD_XP_QUP, VMULAS_U16_QACC_LDBC_INCP,
    VMULAS_U16_QACC_LDBC_INCP_QUP, VMULAS_U8_ACCX, VMULAS_U8_ACCX_LD_IP, VMULAS_U8_ACCX_LD_IP_QUP, VMULAS_U8_ACCX_LD_XP,
    VMULAS_U8_ACCX_LD_XP_QUP, VMULAS_U8_QACC, VMULAS_U8_QACC_LD_IP, VMULAS_U8_QACC_LD_IP_QUP, VMULAS_U8_QACC_LD_XP,
    VMULAS_U8_QACC_LD_XP_QUP, VMULAS_U8_QACC_LDBC_INCP, VMULAS_U8_QACC_LDBC_INCP_QUP, VPRELU_S16, VPRELU_S8, VRELU_S16,
    VRELU_S8, VSL_32, VSMULAS_S16_QACC, VSMULAS_S16_QACC_LD_INCP, VSMULAS_S8_QACC, VSMULAS_S8_QACC_LD_INCP, VSR_32,
    VST_128_IP, VST_128_XP, VST_H_64_IP, VST_H_64_XP, VST_L_64_IP, VST_L_64_XP, VSUBS_S16, VSUBS_S16_LD_INCP,
    VSUBS_S16_ST_INCP, VSUBS_S32, VSUBS_S32_LD_INCP, VSUBS_S32_ST_INCP, VSUBS_S8, VSUBS_S8_LD_INCP, VSUBS_S8_ST_INCP,
    VUNZIP_16, VUNZIP_32, VUNZIP_8, VZIP_16, VZIP_32, VZIP_8, WR_MASK_GPIO_OUT, XORQ, ZERO_ACCX, ZERO_Q, ZERO_QACC,
    LD_QR, MV_QR, ST_QR,
}

/// <summary>The kind of a PIE operand: a QR register, an address register, a floating point register, or an
/// immediate.</summary>
public enum PieOperandKind { Q, A, F, Imm }

/// <summary>An operand field of a PIE instruction: the instruction bits that hold it, least significant first, and
/// for an immediate the scale and whether the field is signed.</summary>
public readonly record struct PieOperand(PieOperandKind Kind, byte[] Bits, int Scale = 1, bool Signed = false)
{
    /// <summary>The operand's value in <paramref name="word"/>: a register number or the scaled immediate.</summary>
    public int Value(uint word)
    {
        int field = 0;
        for (int k = 0; Bits.Length > k; ++k) field |= (int)((word >> Bits[k]) & 1) << k;
        if (Signed) field = (field << (32 - Bits.Length)) >> (32 - Bits.Length);
        return field * Scale;
    }
}

/// <summary>A PIE instruction's encoding: a word of <paramref name="Length"/> bytes is the instruction when its bits
/// under <paramref name="Mask"/> equal <paramref name="Match"/>. The operands are in the assembler's order.</summary>
public sealed record PieEncoding(PieOp Op, string Mnemonic, int Length, uint Mask, uint Match, PieOperand[] Operands);

/// <summary>
/// The PIE encodings. Generated by tools/gen_xtensa_pie.py from Espressif's toolchain (esp-15.2.0_20251204): the
/// opcode bits from the encode functions of the ESP32-S3 configuration overlay (lib/xtensa_esp32s3.so, built from
/// espressif/xtensa-overlays, core esp32s3) and each operand's bits by disassembling single-bit changes with
/// xtensa-esp32s3-elf-objdump; the script then checks every 24-bit word of op0 0 and 4 and a million random 32-bit
/// words against objdump.
/// </summary>
public static class XtensaPie
{
    static PieOperand Q(params byte[] bits) => new(PieOperandKind.Q, bits);

    static PieOperand A(params byte[] bits) => new(PieOperandKind.A, bits);

    static PieOperand F(params byte[] bits) => new(PieOperandKind.F, bits);

    static PieOperand Imm(int scale, bool signed, params byte[] bits) => new(PieOperandKind.Imm, bits, scale, signed);

    /// <summary>The encodings, by <see cref="PieOp"/>.</summary>
    public static readonly PieEncoding[] Encodings =
    [
        new(PieOp.ANDQ, "ee.andq", 3, 0xCF730F, 0xCD3004, [Q(15, 20, 21), Q(4, 6, 7), Q(5, 10, 11)]),
        new(PieOp.BITREV, "ee.bitrev", 3, 0xCF7F0F, 0xCD7B04, [Q(15, 20, 21), A(4, 5, 6, 7)]),
        new(PieOp.CLR_BIT_GPIO_OUT, "ee.clr_bit_gpio_out", 3, 0xFFF00F, 0x764004, [
            Imm(1, false, 4, 5, 6, 7, 8, 9, 10, 11)]),
        new(PieOp.CMUL_S16, "ee.cmul.s16", 3, 0xCF20CF, 0x8E0004, [
            Q(15, 20, 21), Q(8, 9, 10), Q(11, 12, 14), Imm(1, false, 4, 5)]),
        new(PieOp.CMUL_S16_LD_INCP, "ee.cmul.s16.ld.incp", 4, 0xFC700C0E, 0xE0000C0E, [
            Q(19, 24, 25), A(4, 5, 6, 7), Q(16, 17, 18), Q(14, 15, 0), Q(23, 12, 13), Imm(1, false, 8, 9)]),
        new(PieOp.CMUL_S16_ST_INCP, "ee.cmul.s16.st.incp", 4, 0xFF080C0E, 0xE400000E, [
            Q(20, 21, 22), A(4, 5, 6, 7), Q(16, 17, 18), Q(14, 15, 0), Q(23, 12, 13), Imm(1, false, 8, 9)]),
        new(PieOp.FFT_AMS_S16_LD_INCP, "ee.fft.ams.s16.ld.incp", 4, 0xFC00000E, 0xD000000E, [
            Q(8, 9, 10), A(4, 5, 6, 7), Q(23, 12, 13), Q(11, 19, 24), Q(14, 15, 0), Q(20, 21, 22), Q(16, 17, 18),
            Imm(1, false, 25)]),
        new(PieOp.FFT_AMS_S16_LD_INCP_UAUP, "ee.fft.ams.s16.ld.incp.uaup", 4, 0xFC00000E, 0xD400000E, [
            Q(8, 9, 10), A(4, 5, 6, 7), Q(23, 12, 13), Q(11, 19, 24), Q(14, 15, 0), Q(20, 21, 22), Q(16, 17, 18),
            Imm(1, false, 25)]),
        new(PieOp.FFT_AMS_S16_LD_R32_DECP, "ee.fft.ams.s16.ld.r32.decp", 4, 0xFC00000E, 0xD800000E, [
            Q(8, 9, 10), A(4, 5, 6, 7), Q(23, 12, 13), Q(11, 19, 24), Q(14, 15, 0), Q(20, 21, 22), Q(16, 17, 18),
            Imm(1, false, 25)]),
        new(PieOp.FFT_AMS_S16_ST_INCP, "ee.fft.ams.s16.st.incp", 4, 0xF800000E, 0xA000000E, [
            Q(20, 21, 22), Q(19, 24, 25), A(4, 5, 6, 7), A(8, 9, 10, 11), Q(16, 17, 18), Q(14, 15, 0), Q(23, 12, 13),
            Imm(1, false, 26)]),
        new(PieOp.FFT_CMUL_S16_LD_XP, "ee.fft.cmul.s16.ld.xp", 4, 0xFC00000E, 0xDC00000E, [
            Q(23, 12, 13), A(4, 5, 6, 7), A(8, 9, 10, 11), Q(16, 17, 18), Q(14, 15, 0), Q(20, 21, 22),
            Imm(1, false, 19, 24, 25)]),
        new(PieOp.FFT_CMUL_S16_ST_XP, "ee.fft.cmul.s16.st.xp", 4, 0xF800000E, 0xA800000E, [
            Q(14, 15, 0), Q(20, 21, 22), Q(16, 17, 18), A(4, 5, 6, 7), A(8, 9, 10, 11), Imm(1, false, 23, 12, 13),
            Imm(1, false, 19, 24), Imm(1, false, 25, 26)]),
        new(PieOp.FFT_R2BF_S16, "ee.fft.r2bf.s16", 3, 0xCF020F, 0xCC0004, [
            Q(15, 20, 21), Q(12, 13, 14), Q(4, 6, 7), Q(5, 10, 11), Imm(1, false, 8)]),
        new(PieOp.FFT_R2BF_S16_ST_INCP, "ee.fft.r2bf.s16.st.incp", 4, 0xFF082F0E, 0xE808040E, [
            Q(16, 17, 18), Q(14, 15, 0), Q(20, 21, 22), A(4, 5, 6, 7), Imm(1, false, 23, 12)]),
        new(PieOp.FFT_VST_R32_DECP, "ee.fft.vst.r32.decp", 3, 0xCF7B0F, 0xCD3304, [
            Q(15, 20, 21), A(4, 5, 6, 7), Imm(1, false, 10)]),
        new(PieOp.GET_GPIO_IN, "ee.get_gpio_in", 3, 0xFFFF0F, 0x650804, [A(4, 5, 6, 7)]),
        new(PieOp.LD_128_USAR_IP, "ee.ld.128.usar.ip", 3, 0x8F000F, 0x810004, [
            Q(15, 20, 21), A(4, 5, 6, 7), Imm(16, true, 8, 9, 10, 11, 12, 13, 14, 22)]),
        new(PieOp.LD_128_USAR_XP, "ee.ld.128.usar.xp", 3, 0xCF700F, 0x8D0004, [
            Q(15, 20, 21), A(4, 5, 6, 7), A(8, 9, 10, 11)]),
        new(PieOp.LD_ACCX_IP, "ee.ld.accx.ip", 3, 0xBF800F, 0xE0004, [
            A(4, 5, 6, 7), Imm(8, true, 8, 9, 10, 11, 12, 13, 14, 22)]),
        new(PieOp.LD_QACC_H_H_32_IP, "ee.ld.qacc_h.h.32.ip", 3, 0xBF800F, 0x1E0004, [
            A(4, 5, 6, 7), Imm(4, true, 8, 9, 10, 11, 12, 13, 14, 22)]),
        new(PieOp.LD_QACC_H_L_128_IP, "ee.ld.qacc_h.l.128.ip", 3, 0xBF800F, 0x60004, [
            A(4, 5, 6, 7), Imm(16, true, 8, 9, 10, 11, 12, 13, 14, 22)]),
        new(PieOp.LD_QACC_L_H_32_IP, "ee.ld.qacc_l.h.32.ip", 3, 0xBF800F, 0x160004, [
            A(4, 5, 6, 7), Imm(4, true, 8, 9, 10, 11, 12, 13, 14, 22)]),
        new(PieOp.LD_QACC_L_L_128_IP, "ee.ld.qacc_l.l.128.ip", 3, 0xBF800F, 0x4, [
            A(4, 5, 6, 7), Imm(16, true, 8, 9, 10, 11, 12, 13, 14, 22)]),
        new(PieOp.LD_UA_STATE_IP, "ee.ld.ua_state.ip", 3, 0xBF800F, 0x100004, [
            A(4, 5, 6, 7), Imm(16, true, 8, 9, 10, 11, 12, 13, 14, 22)]),
        new(PieOp.LDF_128_IP, "ee.ldf.128.ip", 4, 0xF800000E, 0x8000000E, [
            F(19, 24, 25, 26), F(0, 16, 17, 18), F(12, 13, 14, 15), F(20, 21, 22, 23), A(4, 5, 6, 7),
            Imm(16, true, 8, 9, 10, 11)]),
        new(PieOp.LDF_128_XP, "ee.ldf.128.xp", 4, 0xF800000E, 0x8800000E, [
            F(19, 24, 25, 26), F(0, 16, 17, 18), F(12, 13, 14, 15), F(20, 21, 22, 23), A(4, 5, 6, 7), A(8, 9, 10, 11)]),
        new(PieOp.LDF_64_IP, "ee.ldf.64.ip", 4, 0xFC000E0E, 0xE000040E, [
            F(12, 13, 14, 15), F(20, 21, 22, 23), A(4, 5, 6, 7), Imm(8, true, 8, 0, 16, 17, 18, 19, 24, 25)]),
        new(PieOp.LDF_64_XP, "ee.ldf.64.xp", 3, 0xF000F, 0x60000, [
            F(12, 13, 14, 15), F(20, 21, 22, 23), A(4, 5, 6, 7), A(8, 9, 10, 11)]),
        new(PieOp.LDQA_S16_128_IP, "ee.ldqa.s16.128.ip", 3, 0xBF800F, 0x10004, [
            A(4, 5, 6, 7), Imm(16, true, 8, 9, 10, 11, 12, 13, 14, 22)]),
        new(PieOp.LDQA_S16_128_XP, "ee.ldqa.s16.128.xp", 3, 0xFFF00F, 0x7E4004, [A(4, 5, 6, 7), A(8, 9, 10, 11)]),
        new(PieOp.LDQA_S8_128_IP, "ee.ldqa.s8.128.ip", 3, 0xBF800F, 0x110004, [
            A(4, 5, 6, 7), Imm(16, true, 8, 9, 10, 11, 12, 13, 14, 22)]),
        new(PieOp.LDQA_S8_128_XP, "ee.ldqa.s8.128.xp", 3, 0xFFF00F, 0x714004, [A(4, 5, 6, 7), A(8, 9, 10, 11)]),
        new(PieOp.LDQA_U16_128_IP, "ee.ldqa.u16.128.ip", 3, 0xBF800F, 0x50004, [
            A(4, 5, 6, 7), Imm(16, true, 8, 9, 10, 11, 12, 13, 14, 22)]),
        new(PieOp.LDQA_U16_128_XP, "ee.ldqa.u16.128.xp", 3, 0xFFF00F, 0x7A4004, [A(4, 5, 6, 7), A(8, 9, 10, 11)]),
        new(PieOp.LDQA_U8_128_IP, "ee.ldqa.u8.128.ip", 3, 0xBF800F, 0x150004, [
            A(4, 5, 6, 7), Imm(16, true, 8, 9, 10, 11, 12, 13, 14, 22)]),
        new(PieOp.LDQA_U8_128_XP, "ee.ldqa.u8.128.xp", 3, 0xFFF00F, 0x704004, [A(4, 5, 6, 7), A(8, 9, 10, 11)]),
        new(PieOp.LDXQ_32, "ee.ldxq.32", 4, 0xFE700F0E, 0xE0700D0E, [
            Q(16, 17, 18), Q(14, 15, 0), A(4, 5, 6, 7), Imm(1, false, 19, 24), Imm(1, false, 23, 12, 13)]),
        new(PieOp.MOV_S16_QACC, "ee.mov.s16.qacc", 3, 0xCF7FFF, 0xCD7F24, [Q(15, 20, 21)]),
        new(PieOp.MOV_S8_QACC, "ee.mov.s8.qacc", 3, 0xCF7FFF, 0xCD7F34, [Q(15, 20, 21)]),
        new(PieOp.MOV_U16_QACC, "ee.mov.u16.qacc", 3, 0xCF7FFF, 0xCD7F64, [Q(15, 20, 21)]),
        new(PieOp.MOV_U8_QACC, "ee.mov.u8.qacc", 3, 0xCF7FFF, 0xCD7F74, [Q(15, 20, 21)]),
        new(PieOp.MOVI_32_A, "ee.movi.32.a", 3, 0xCF730F, 0xCD7104, [
            Q(15, 20, 21), A(4, 5, 6, 7), Imm(1, false, 10, 11)]),
        new(PieOp.MOVI_32_Q, "ee.movi.32.q", 3, 0xCF730F, 0xCD3204, [
            Q(15, 20, 21), A(4, 5, 6, 7), Imm(1, false, 10, 11)]),
        new(PieOp.NOTQ, "ee.notq", 3, 0xCF7F2F, 0xCD7F04, [Q(15, 20, 21), Q(4, 6, 7)]),
        new(PieOp.ORQ, "ee.orq", 3, 0xCF730F, 0xCD7004, [Q(15, 20, 21), Q(4, 6, 7), Q(5, 10, 11)]),
        new(PieOp.SET_BIT_GPIO_OUT, "ee.set_bit_gpio_out", 3, 0xFFF00F, 0x754004, [
            Imm(1, false, 4, 5, 6, 7, 8, 9, 10, 11)]),
        new(PieOp.SLCI_2Q, "ee.slci.2q", 3, 0xCF0F0F, 0xCC0604, [
            Q(15, 20, 21), Q(12, 13, 14), Imm(1, false, 4, 5, 6, 7)]),
        new(PieOp.SLCXXP_2Q, "ee.slcxxp.2q", 3, 0xCF000F, 0x860004, [
            Q(15, 20, 21), Q(12, 13, 14), A(4, 5, 6, 7), A(8, 9, 10, 11)]),
        new(PieOp.SRC_Q, "ee.src.q", 3, 0xCF0F8F, 0xCC0304, [Q(4, 5, 6), Q(12, 13, 14), Q(15, 20, 21)]),
        new(PieOp.SRC_Q_LD_IP, "ee.src.q.ld.ip", 4, 0xFC000C0E, 0xE000000E, [
            Q(16, 17, 18), A(4, 5, 6, 7), Imm(16, true, 8, 9, 23, 12, 13, 19, 24, 25), Q(14, 15, 0), Q(20, 21, 22)]),
        new(PieOp.SRC_Q_LD_XP, "ee.src.q.ld.xp", 4, 0xFF88300E, 0xE800000E, [
            Q(16, 17, 18), A(4, 5, 6, 7), A(8, 9, 10, 11), Q(14, 15, 0), Q(20, 21, 22)]),
        new(PieOp.SRC_Q_QUP, "ee.src.q.qup", 3, 0xCF0F8F, 0xCC0704, [Q(4, 5, 6), Q(12, 13, 14), Q(15, 20, 21)]),
        new(PieOp.SRCI_2Q, "ee.srci.2q", 3, 0xCF0F0F, 0xCC0A04, [
            Q(15, 20, 21), Q(12, 13, 14), Imm(1, false, 4, 5, 6, 7)]),
        new(PieOp.SRCMB_S16_QACC, "ee.srcmb.s16.qacc", 3, 0xCF7B0F, 0xCD7204, [
            Q(15, 20, 21), A(4, 5, 6, 7), Imm(1, false, 10)]),
        new(PieOp.SRCMB_S8_QACC, "ee.srcmb.s8.qacc", 3, 0xCF7B0F, 0xCD7A04, [
            Q(15, 20, 21), A(4, 5, 6, 7), Imm(1, false, 10)]),
        new(PieOp.SRCQ_128_ST_INCP, "ee.srcq.128.st.incp", 3, 0xCF0F0F, 0xCC0E04, [
            Q(12, 13, 14), Q(15, 20, 21), A(4, 5, 6, 7)]),
        new(PieOp.SRCXXP_2Q, "ee.srcxxp.2q", 3, 0xCF000F, 0xC60004, [
            Q(15, 20, 21), Q(12, 13, 14), A(4, 5, 6, 7), A(8, 9, 10, 11)]),
        new(PieOp.SRS_ACCX, "ee.srs.accx", 3, 0xFFB00F, 0x7E1004, [A(8, 9, 10, 11), A(4, 5, 6, 7), Imm(1, false, 14)]),
        new(PieOp.ST_ACCX_IP, "ee.st.accx.ip", 3, 0xBF800F, 0x20004, [
            A(4, 5, 6, 7), Imm(8, true, 8, 9, 10, 11, 12, 13, 14, 22)]),
        new(PieOp.ST_QACC_H_H_32_IP, "ee.st.qacc_h.h.32.ip", 3, 0xBF800F, 0x120004, [
            A(4, 5, 6, 7), Imm(4, true, 8, 9, 10, 11, 12, 13, 14, 22)]),
        new(PieOp.ST_QACC_H_L_128_IP, "ee.st.qacc_h.l.128.ip", 3, 0xBF800F, 0xD0004, [
            A(4, 5, 6, 7), Imm(16, true, 8, 9, 10, 11, 12, 13, 14, 22)]),
        new(PieOp.ST_QACC_L_H_32_IP, "ee.st.qacc_l.h.32.ip", 3, 0xBF800F, 0x1D0004, [
            A(4, 5, 6, 7), Imm(4, true, 8, 9, 10, 11, 12, 13, 14, 22)]),
        new(PieOp.ST_QACC_L_L_128_IP, "ee.st.qacc_l.l.128.ip", 3, 0xBF800F, 0xC0004, [
            A(4, 5, 6, 7), Imm(16, true, 8, 9, 10, 11, 12, 13, 14, 22)]),
        new(PieOp.ST_UA_STATE_IP, "ee.st.ua_state.ip", 3, 0xBF800F, 0x1C0004, [
            A(4, 5, 6, 7), Imm(16, true, 8, 9, 10, 11, 12, 13, 14, 22)]),
        new(PieOp.STF_128_IP, "ee.stf.128.ip", 4, 0xF800000E, 0x9000000E, [
            F(19, 24, 25, 26), F(0, 16, 17, 18), F(12, 13, 14, 15), F(20, 21, 22, 23), A(4, 5, 6, 7),
            Imm(16, true, 8, 9, 10, 11)]),
        new(PieOp.STF_128_XP, "ee.stf.128.xp", 4, 0xF800000E, 0x9800000E, [
            F(19, 24, 25, 26), F(0, 16, 17, 18), F(12, 13, 14, 15), F(20, 21, 22, 23), A(4, 5, 6, 7), A(8, 9, 10, 11)]),
        new(PieOp.STF_64_IP, "ee.stf.64.ip", 4, 0xFC000E0E, 0xE000060E, [
            F(12, 13, 14, 15), F(20, 21, 22, 23), A(4, 5, 6, 7), Imm(8, true, 8, 0, 16, 17, 18, 19, 24, 25)]),
        new(PieOp.STF_64_XP, "ee.stf.64.xp", 3, 0xF000F, 0x70000, [
            F(12, 13, 14, 15), F(20, 21, 22, 23), A(4, 5, 6, 7), A(8, 9, 10, 11)]),
        new(PieOp.STXQ_32, "ee.stxq.32", 4, 0xFE070F0E, 0xE600000E, [
            Q(20, 21, 22), Q(14, 15, 0), A(4, 5, 6, 7), Imm(1, false, 19, 24), Imm(1, false, 23, 12, 13)]),
        new(PieOp.VADDS_S16, "ee.vadds.s16", 3, 0xCF20FF, 0x8E0064, [Q(15, 20, 21), Q(8, 9, 10), Q(11, 12, 14)]),
        new(PieOp.VADDS_S16_LD_INCP, "ee.vadds.s16.ld.incp", 4, 0xFC700F0E, 0xE0200D0E, [
            Q(19, 24, 25), A(4, 5, 6, 7), Q(16, 17, 18), Q(14, 15, 0), Q(23, 12, 13)]),
        new(PieOp.VADDS_S16_ST_INCP, "ee.vadds.s16.st.incp", 4, 0xFF080F0E, 0xE408000E, [
            Q(20, 21, 22), A(4, 5, 6, 7), Q(16, 17, 18), Q(14, 15, 0), Q(23, 12, 13)]),
        new(PieOp.VADDS_S32, "ee.vadds.s32", 3, 0xCF20FF, 0x8E0074, [Q(15, 20, 21), Q(8, 9, 10), Q(11, 12, 14)]),
        new(PieOp.VADDS_S32_LD_INCP, "ee.vadds.s32.ld.incp", 4, 0xFC700F0E, 0xE0300D0E, [
            Q(19, 24, 25), A(4, 5, 6, 7), Q(16, 17, 18), Q(14, 15, 0), Q(23, 12, 13)]),
        new(PieOp.VADDS_S32_ST_INCP, "ee.vadds.s32.st.incp", 4, 0xFF080F0E, 0xE408010E, [
            Q(20, 21, 22), A(4, 5, 6, 7), Q(16, 17, 18), Q(14, 15, 0), Q(23, 12, 13)]),
        new(PieOp.VADDS_S8, "ee.vadds.s8", 3, 0xCF20FF, 0x8E0084, [Q(15, 20, 21), Q(8, 9, 10), Q(11, 12, 14)]),
        new(PieOp.VADDS_S8_LD_INCP, "ee.vadds.s8.ld.incp", 4, 0xFC700F0E, 0xE0100C0E, [
            Q(19, 24, 25), A(4, 5, 6, 7), Q(16, 17, 18), Q(14, 15, 0), Q(23, 12, 13)]),
        new(PieOp.VADDS_S8_ST_INCP, "ee.vadds.s8.st.incp", 4, 0xFF080F0E, 0xE408020E, [
            Q(20, 21, 22), A(4, 5, 6, 7), Q(16, 17, 18), Q(14, 15, 0), Q(23, 12, 13)]),
        new(PieOp.VCMP_EQ_S16, "ee.vcmp.eq.s16", 3, 0xCF20FF, 0x8E0094, [Q(15, 20, 21), Q(8, 9, 10), Q(11, 12, 14)]),
        new(PieOp.VCMP_EQ_S32, "ee.vcmp.eq.s32", 3, 0xCF20FF, 0x8E00A4, [Q(15, 20, 21), Q(8, 9, 10), Q(11, 12, 14)]),
        new(PieOp.VCMP_EQ_S8, "ee.vcmp.eq.s8", 3, 0xCF20FF, 0x8E00B4, [Q(15, 20, 21), Q(8, 9, 10), Q(11, 12, 14)]),
        new(PieOp.VCMP_GT_S16, "ee.vcmp.gt.s16", 3, 0xCF20FF, 0x8E00C4, [Q(15, 20, 21), Q(8, 9, 10), Q(11, 12, 14)]),
        new(PieOp.VCMP_GT_S32, "ee.vcmp.gt.s32", 3, 0xCF20FF, 0x8E00D4, [Q(15, 20, 21), Q(8, 9, 10), Q(11, 12, 14)]),
        new(PieOp.VCMP_GT_S8, "ee.vcmp.gt.s8", 3, 0xCF20FF, 0x8E00E4, [Q(15, 20, 21), Q(8, 9, 10), Q(11, 12, 14)]),
        new(PieOp.VCMP_LT_S16, "ee.vcmp.lt.s16", 3, 0xCF20FF, 0x8E00F4, [Q(15, 20, 21), Q(8, 9, 10), Q(11, 12, 14)]),
        new(PieOp.VCMP_LT_S32, "ee.vcmp.lt.s32", 3, 0xCF20FF, 0x8E2004, [Q(15, 20, 21), Q(8, 9, 10), Q(11, 12, 14)]),
        new(PieOp.VCMP_LT_S8, "ee.vcmp.lt.s8", 3, 0xCF20FF, 0x8E2014, [Q(15, 20, 21), Q(8, 9, 10), Q(11, 12, 14)]),
        new(PieOp.VLD_128_IP, "ee.vld.128.ip", 3, 0x8F000F, 0x830004, [
            Q(15, 20, 21), A(4, 5, 6, 7), Imm(16, true, 8, 9, 10, 11, 12, 13, 14, 22)]),
        new(PieOp.VLD_128_XP, "ee.vld.128.xp", 3, 0xCF700F, 0x8D2004, [Q(15, 20, 21), A(4, 5, 6, 7), A(8, 9, 10, 11)]),
        new(PieOp.VLD_H_64_IP, "ee.vld.h.64.ip", 3, 0x8F000F, 0x880004, [
            Q(15, 20, 21), A(4, 5, 6, 7), Imm(8, true, 8, 9, 10, 11, 12, 13, 14, 22)]),
        new(PieOp.VLD_H_64_XP, "ee.vld.h.64.xp", 3, 0xCF700F, 0x8D6004, [
            Q(15, 20, 21), A(4, 5, 6, 7), A(8, 9, 10, 11)]),
        new(PieOp.VLD_L_64_IP, "ee.vld.l.64.ip", 3, 0x8F000F, 0x890004, [
            Q(15, 20, 21), A(4, 5, 6, 7), Imm(8, true, 8, 9, 10, 11, 12, 13, 14, 22)]),
        new(PieOp.VLD_L_64_XP, "ee.vld.l.64.xp", 3, 0xCF700F, 0x8D3004, [
            Q(15, 20, 21), A(4, 5, 6, 7), A(8, 9, 10, 11)]),
        new(PieOp.VLDBC_16, "ee.vldbc.16", 3, 0xCF7F0F, 0xCD7304, [Q(15, 20, 21), A(4, 5, 6, 7)]),
        new(PieOp.VLDBC_16_IP, "ee.vldbc.16.ip", 3, 0xCF000F, 0x850004, [
            Q(15, 20, 21), A(4, 5, 6, 7), Imm(2, false, 8, 9, 10, 11, 12, 13, 14)]),
        new(PieOp.VLDBC_16_XP, "ee.vldbc.16.xp", 3, 0xCF700F, 0x8D4004, [
            Q(15, 20, 21), A(4, 5, 6, 7), A(8, 9, 10, 11)]),
        new(PieOp.VLDBC_32, "ee.vldbc.32", 3, 0xCF7F0F, 0xCD7704, [Q(15, 20, 21), A(4, 5, 6, 7)]),
        new(PieOp.VLDBC_32_IP, "ee.vldbc.32.ip", 3, 0x8F000F, 0x820004, [
            Q(15, 20, 21), A(4, 5, 6, 7), Imm(4, true, 8, 9, 10, 11, 12, 13, 14, 22)]),
        new(PieOp.VLDBC_32_XP, "ee.vldbc.32.xp", 3, 0xCF700F, 0x8D1004, [
            Q(15, 20, 21), A(4, 5, 6, 7), A(8, 9, 10, 11)]),
        new(PieOp.VLDBC_8, "ee.vldbc.8", 3, 0xCF7F0F, 0xCD3B04, [Q(15, 20, 21), A(4, 5, 6, 7)]),
        new(PieOp.VLDBC_8_IP, "ee.vldbc.8.ip", 3, 0xCF000F, 0xC50004, [
            Q(15, 20, 21), A(4, 5, 6, 7), Imm(1, false, 8, 9, 10, 11, 12, 13, 14)]),
        new(PieOp.VLDBC_8_XP, "ee.vldbc.8.xp", 3, 0xCF700F, 0x8D5004, [Q(15, 20, 21), A(4, 5, 6, 7), A(8, 9, 10, 11)]),
        new(PieOp.VLDHBC_16_INCP, "ee.vldhbc.16.incp", 3, 0xCF0F0F, 0xCC0204, [
            Q(15, 20, 21), Q(12, 13, 14), A(4, 5, 6, 7)]),
        new(PieOp.VMAX_S16, "ee.vmax.s16", 3, 0xCF20FF, 0x8E2024, [Q(15, 20, 21), Q(8, 9, 10), Q(11, 12, 14)]),
        new(PieOp.VMAX_S16_LD_INCP, "ee.vmax.s16.ld.incp", 4, 0xFC700F0E, 0xE0100D0E, [
            Q(19, 24, 25), A(4, 5, 6, 7), Q(16, 17, 18), Q(14, 15, 0), Q(23, 12, 13)]),
        new(PieOp.VMAX_S16_ST_INCP, "ee.vmax.s16.st.incp", 4, 0xFF080F0E, 0xE408030E, [
            Q(20, 21, 22), A(4, 5, 6, 7), Q(16, 17, 18), Q(14, 15, 0), Q(23, 12, 13)]),
        new(PieOp.VMAX_S32, "ee.vmax.s32", 3, 0xCF20FF, 0x8E2034, [Q(15, 20, 21), Q(8, 9, 10), Q(11, 12, 14)]),
        new(PieOp.VMAX_S32_LD_INCP, "ee.vmax.s32.ld.incp", 4, 0xFC700F0E, 0xE0100E0E, [
            Q(19, 24, 25), A(4, 5, 6, 7), Q(16, 17, 18), Q(14, 15, 0), Q(23, 12, 13)]),
        new(PieOp.VMAX_S32_ST_INCP, "ee.vmax.s32.st.incp", 4, 0xFF080F0E, 0xE500000E, [
            Q(20, 21, 22), A(4, 5, 6, 7), Q(16, 17, 18), Q(14, 15, 0), Q(23, 12, 13)]),
        new(PieOp.VMAX_S8, "ee.vmax.s8", 3, 0xCF20FF, 0x8E2044, [Q(15, 20, 21), Q(8, 9, 10), Q(11, 12, 14)]),
        new(PieOp.VMAX_S8_LD_INCP, "ee.vmax.s8.ld.incp", 4, 0xFC700F0E, 0xE0100F0E, [
            Q(19, 24, 25), A(4, 5, 6, 7), Q(16, 17, 18), Q(14, 15, 0), Q(23, 12, 13)]),
        new(PieOp.VMAX_S8_ST_INCP, "ee.vmax.s8.st.incp", 4, 0xFF080F0E, 0xE508000E, [
            Q(20, 21, 22), A(4, 5, 6, 7), Q(16, 17, 18), Q(14, 15, 0), Q(23, 12, 13)]),
        new(PieOp.VMIN_S16, "ee.vmin.s16", 3, 0xCF20FF, 0x8E2054, [Q(15, 20, 21), Q(8, 9, 10), Q(11, 12, 14)]),
        new(PieOp.VMIN_S16_LD_INCP, "ee.vmin.s16.ld.incp", 4, 0xFC700F0E, 0xE0200E0E, [
            Q(19, 24, 25), A(4, 5, 6, 7), Q(16, 17, 18), Q(14, 15, 0), Q(23, 12, 13)]),
        new(PieOp.VMIN_S16_ST_INCP, "ee.vmin.s16.st.incp", 4, 0xFF080F0E, 0xE500010E, [
            Q(20, 21, 22), A(4, 5, 6, 7), Q(16, 17, 18), Q(14, 15, 0), Q(23, 12, 13)]),
        new(PieOp.VMIN_S32, "ee.vmin.s32", 3, 0xCF20FF, 0x8E2064, [Q(15, 20, 21), Q(8, 9, 10), Q(11, 12, 14)]),
        new(PieOp.VMIN_S32_LD_INCP, "ee.vmin.s32.ld.incp", 4, 0xFC700F0E, 0xE0300E0E, [
            Q(19, 24, 25), A(4, 5, 6, 7), Q(16, 17, 18), Q(14, 15, 0), Q(23, 12, 13)]),
        new(PieOp.VMIN_S32_ST_INCP, "ee.vmin.s32.st.incp", 4, 0xFF080F0E, 0xE508010E, [
            Q(20, 21, 22), A(4, 5, 6, 7), Q(16, 17, 18), Q(14, 15, 0), Q(23, 12, 13)]),
        new(PieOp.VMIN_S8, "ee.vmin.s8", 3, 0xCF20FF, 0x8E2074, [Q(15, 20, 21), Q(8, 9, 10), Q(11, 12, 14)]),
        new(PieOp.VMIN_S8_LD_INCP, "ee.vmin.s8.ld.incp", 4, 0xFC700F0E, 0xE0200F0E, [
            Q(19, 24, 25), A(4, 5, 6, 7), Q(16, 17, 18), Q(14, 15, 0), Q(23, 12, 13)]),
        new(PieOp.VMIN_S8_ST_INCP, "ee.vmin.s8.st.incp", 4, 0xFF080F0E, 0xE500020E, [
            Q(20, 21, 22), A(4, 5, 6, 7), Q(16, 17, 18), Q(14, 15, 0), Q(23, 12, 13)]),
        new(PieOp.VMUL_S16, "ee.vmul.s16", 3, 0xCF20FF, 0x8E2084, [Q(15, 20, 21), Q(8, 9, 10), Q(11, 12, 14)]),
        new(PieOp.VMUL_S16_LD_INCP, "ee.vmul.s16.ld.incp", 4, 0xFC700F0E, 0xE0300F0E, [
            Q(19, 24, 25), A(4, 5, 6, 7), Q(16, 17, 18), Q(14, 15, 0), Q(23, 12, 13)]),
        new(PieOp.VMUL_S16_ST_INCP, "ee.vmul.s16.st.incp", 4, 0xFF080F0E, 0xE508020E, [
            Q(20, 21, 22), A(4, 5, 6, 7), Q(16, 17, 18), Q(14, 15, 0), Q(23, 12, 13)]),
        new(PieOp.VMUL_S8, "ee.vmul.s8", 3, 0xCF20FF, 0x8E2094, [Q(15, 20, 21), Q(8, 9, 10), Q(11, 12, 14)]),
        new(PieOp.VMUL_S8_LD_INCP, "ee.vmul.s8.ld.incp", 4, 0xFC700F0E, 0xE0400C0E, [
            Q(19, 24, 25), A(4, 5, 6, 7), Q(16, 17, 18), Q(14, 15, 0), Q(23, 12, 13)]),
        new(PieOp.VMUL_S8_ST_INCP, "ee.vmul.s8.st.incp", 4, 0xFF080F0E, 0xE500030E, [
            Q(20, 21, 22), A(4, 5, 6, 7), Q(16, 17, 18), Q(14, 15, 0), Q(23, 12, 13)]),
        new(PieOp.VMUL_U16, "ee.vmul.u16", 3, 0xCF20FF, 0x8E20A4, [Q(15, 20, 21), Q(8, 9, 10), Q(11, 12, 14)]),
        new(PieOp.VMUL_U16_LD_INCP, "ee.vmul.u16.ld.incp", 4, 0xFC700F0E, 0xE0500C0E, [
            Q(19, 24, 25), A(4, 5, 6, 7), Q(16, 17, 18), Q(14, 15, 0), Q(23, 12, 13)]),
        new(PieOp.VMUL_U16_ST_INCP, "ee.vmul.u16.st.incp", 4, 0xFF080F0E, 0xE508030E, [
            Q(20, 21, 22), A(4, 5, 6, 7), Q(16, 17, 18), Q(14, 15, 0), Q(23, 12, 13)]),
        new(PieOp.VMUL_U8, "ee.vmul.u8", 3, 0xCF20FF, 0x8E20B4, [Q(15, 20, 21), Q(8, 9, 10), Q(11, 12, 14)]),
        new(PieOp.VMUL_U8_LD_INCP, "ee.vmul.u8.ld.incp", 4, 0xFC700F0E, 0xE0600C0E, [
            Q(19, 24, 25), A(4, 5, 6, 7), Q(16, 17, 18), Q(14, 15, 0), Q(23, 12, 13)]),
        new(PieOp.VMUL_U8_ST_INCP, "ee.vmul.u8.st.incp", 4, 0xFF080F0E, 0xE808000E, [
            Q(20, 21, 22), A(4, 5, 6, 7), Q(16, 17, 18), Q(14, 15, 0), Q(23, 12, 13)]),
        new(PieOp.VMULAS_S16_ACCX, "ee.vmulas.s16.accx", 3, 0xFFA0FF, 0x1A0084, [Q(8, 9, 10), Q(11, 12, 14)]),
        new(PieOp.VMULAS_S16_ACCX_LD_IP, "ee.vmulas.s16.accx.ld.ip", 4, 0xF077000E, 0xF000000E, [
            Q(19, 24, 25), A(4, 5, 6, 7), Imm(16, true, 8, 9, 10, 11, 26, 27), Q(14, 15, 0), Q(23, 12, 13)]),
        new(PieOp.VMULAS_S16_ACCX_LD_IP_QUP, "ee.vmulas.s16.accx.ld.ip.qup", 4, 0xF000000E, 0xE, [
            Q(19, 24, 25), A(4, 5, 6, 7), Imm(16, true, 8, 9, 10, 11, 26, 27), Q(14, 15, 0), Q(23, 12, 13),
            Q(20, 21, 22), Q(16, 17, 18)]),
        new(PieOp.VMULAS_S16_ACCX_LD_XP, "ee.vmulas.s16.accx.ld.xp", 4, 0xFC77000E, 0xF010000E, [
            Q(19, 24, 25), A(4, 5, 6, 7), A(8, 9, 10, 11), Q(14, 15, 0), Q(23, 12, 13)]),
        new(PieOp.VMULAS_S16_ACCX_LD_XP_QUP, "ee.vmulas.s16.accx.ld.xp.qup", 4, 0xFC00000E, 0xB000000E, [
            Q(19, 24, 25), A(4, 5, 6, 7), A(8, 9, 10, 11), Q(14, 15, 0), Q(23, 12, 13), Q(20, 21, 22), Q(16, 17, 18)]),
        new(PieOp.VMULAS_S16_QACC, "ee.vmulas.s16.qacc", 3, 0xFFA0FF, 0x1A2084, [Q(8, 9, 10), Q(11, 12, 14)]),
        new(PieOp.VMULAS_S16_QACC_LD_IP, "ee.vmulas.s16.qacc.ld.ip", 4, 0xF077000E, 0xF001000E, [
            Q(19, 24, 25), A(4, 5, 6, 7), Imm(16, true, 8, 9, 10, 11, 26, 27), Q(14, 15, 0), Q(23, 12, 13)]),
        new(PieOp.VMULAS_S16_QACC_LD_IP_QUP, "ee.vmulas.s16.qacc.ld.ip.qup", 4, 0xF000000E, 0x1000000E, [
            Q(19, 24, 25), A(4, 5, 6, 7), Imm(16, true, 8, 9, 10, 11, 26, 27), Q(14, 15, 0), Q(23, 12, 13),
            Q(20, 21, 22), Q(16, 17, 18)]),
        new(PieOp.VMULAS_S16_QACC_LD_XP, "ee.vmulas.s16.qacc.ld.xp", 4, 0xFC77000E, 0xF011000E, [
            Q(19, 24, 25), A(4, 5, 6, 7), A(8, 9, 10, 11), Q(14, 15, 0), Q(23, 12, 13)]),
        new(PieOp.VMULAS_S16_QACC_LD_XP_QUP, "ee.vmulas.s16.qacc.ld.xp.qup", 4, 0xFC00000E, 0xB400000E, [
            Q(19, 24, 25), A(4, 5, 6, 7), A(8, 9, 10, 11), Q(14, 15, 0), Q(23, 12, 13), Q(20, 21, 22), Q(16, 17, 18)]),
        new(PieOp.VMULAS_S16_QACC_LDBC_INCP, "ee.vmulas.s16.qacc.ldbc.incp", 3, 0xEF000F, 0x870004, [
            Q(13, 15, 20), A(4, 5, 6, 7), Q(8, 9, 10), Q(11, 12, 14)]),
        new(PieOp.VMULAS_S16_QACC_LDBC_INCP_QUP, "ee.vmulas.s16.qacc.ldbc.incp.qup", 4, 0xFC000F0E, 0xE000080E, [
            Q(19, 24, 25), A(4, 5, 6, 7), Q(14, 15, 0), Q(23, 12, 13), Q(20, 21, 22), Q(16, 17, 18)]),
        new(PieOp.VMULAS_S8_ACCX, "ee.vmulas.s8.accx", 3, 0xFFA0FF, 0x1A00C4, [Q(8, 9, 10), Q(11, 12, 14)]),
        new(PieOp.VMULAS_S8_ACCX_LD_IP, "ee.vmulas.s8.accx.ld.ip", 4, 0xF077000E, 0xF002000E, [
            Q(19, 24, 25), A(4, 5, 6, 7), Imm(16, true, 8, 9, 10, 11, 26, 27), Q(14, 15, 0), Q(23, 12, 13)]),
        new(PieOp.VMULAS_S8_ACCX_LD_IP_QUP, "ee.vmulas.s8.accx.ld.ip.qup", 4, 0xF000000E, 0x2000000E, [
            Q(19, 24, 25), A(4, 5, 6, 7), Imm(16, true, 8, 9, 10, 11, 26, 27), Q(14, 15, 0), Q(23, 12, 13),
            Q(20, 21, 22), Q(16, 17, 18)]),
        new(PieOp.VMULAS_S8_ACCX_LD_XP, "ee.vmulas.s8.accx.ld.xp", 4, 0xFC77000E, 0xF012000E, [
            Q(19, 24, 25), A(4, 5, 6, 7), A(8, 9, 10, 11), Q(14, 15, 0), Q(23, 12, 13)]),
        new(PieOp.VMULAS_S8_ACCX_LD_XP_QUP, "ee.vmulas.s8.accx.ld.xp.qup", 4, 0xFC00000E, 0xB800000E, [
            Q(19, 24, 25), A(4, 5, 6, 7), A(8, 9, 10, 11), Q(14, 15, 0), Q(23, 12, 13), Q(20, 21, 22), Q(16, 17, 18)]),
        new(PieOp.VMULAS_S8_QACC, "ee.vmulas.s8.qacc", 3, 0xFFA0FF, 0x1A20C4, [Q(8, 9, 10), Q(11, 12, 14)]),
        new(PieOp.VMULAS_S8_QACC_LD_IP, "ee.vmulas.s8.qacc.ld.ip", 4, 0xF077000E, 0xF003000E, [
            Q(19, 24, 25), A(4, 5, 6, 7), Imm(16, true, 8, 9, 10, 11, 26, 27), Q(14, 15, 0), Q(23, 12, 13)]),
        new(PieOp.VMULAS_S8_QACC_LD_IP_QUP, "ee.vmulas.s8.qacc.ld.ip.qup", 4, 0xF000000E, 0x3000000E, [
            Q(19, 24, 25), A(4, 5, 6, 7), Imm(16, true, 8, 9, 10, 11, 26, 27), Q(14, 15, 0), Q(23, 12, 13),
            Q(20, 21, 22), Q(16, 17, 18)]),
        new(PieOp.VMULAS_S8_QACC_LD_XP, "ee.vmulas.s8.qacc.ld.xp", 4, 0xFC77000E, 0xF013000E, [
            Q(19, 24, 25), A(4, 5, 6, 7), A(8, 9, 10, 11), Q(14, 15, 0), Q(23, 12, 13)]),
        new(PieOp.VMULAS_S8_QACC_LD_XP_QUP, "ee.vmulas.s8.qacc.ld.xp.qup", 4, 0xFC00000E, 0xBC00000E, [
            Q(19, 24, 25), A(4, 5, 6, 7), A(8, 9, 10, 11), Q(14, 15, 0), Q(23, 12, 13), Q(20, 21, 22), Q(16, 17, 18)]),
        new(PieOp.VMULAS_S8_QACC_LDBC_INCP, "ee.vmulas.s8.qacc.ldbc.incp", 3, 0xEF000F, 0xA70004, [
            Q(13, 15, 20), A(4, 5, 6, 7), Q(8, 9, 10), Q(11, 12, 14)]),
        new(PieOp.VMULAS_S8_QACC_LDBC_INCP_QUP, "ee.vmulas.s8.qacc.ldbc.incp.qup", 4, 0xFC000F0E, 0xE000090E, [
            Q(19, 24, 25), A(4, 5, 6, 7), Q(14, 15, 0), Q(23, 12, 13), Q(20, 21, 22), Q(16, 17, 18)]),
        new(PieOp.VMULAS_U16_ACCX, "ee.vmulas.u16.accx", 3, 0xFFA0FF, 0xA0084, [Q(8, 9, 10), Q(11, 12, 14)]),
        new(PieOp.VMULAS_U16_ACCX_LD_IP, "ee.vmulas.u16.accx.ld.ip", 4, 0xF077000E, 0xF004000E, [
            Q(19, 24, 25), A(4, 5, 6, 7), Imm(16, true, 8, 9, 10, 11, 26, 27), Q(14, 15, 0), Q(23, 12, 13)]),
        new(PieOp.VMULAS_U16_ACCX_LD_IP_QUP, "ee.vmulas.u16.accx.ld.ip.qup", 4, 0xF000000E, 0x4000000E, [
            Q(19, 24, 25), A(4, 5, 6, 7), Imm(16, true, 8, 9, 10, 11, 26, 27), Q(14, 15, 0), Q(23, 12, 13),
            Q(20, 21, 22), Q(16, 17, 18)]),
        new(PieOp.VMULAS_U16_ACCX_LD_XP, "ee.vmulas.u16.accx.ld.xp", 4, 0xFC77000E, 0xF014000E, [
            Q(19, 24, 25), A(4, 5, 6, 7), A(8, 9, 10, 11), Q(14, 15, 0), Q(23, 12, 13)]),
        new(PieOp.VMULAS_U16_ACCX_LD_XP_QUP, "ee.vmulas.u16.accx.ld.xp.qup", 4, 0xFC00000E, 0xC000000E, [
            Q(19, 24, 25), A(4, 5, 6, 7), A(8, 9, 10, 11), Q(14, 15, 0), Q(23, 12, 13), Q(20, 21, 22), Q(16, 17, 18)]),
        new(PieOp.VMULAS_U16_QACC, "ee.vmulas.u16.qacc", 3, 0xFFA0FF, 0xA2084, [Q(8, 9, 10), Q(11, 12, 14)]),
        new(PieOp.VMULAS_U16_QACC_LD_IP, "ee.vmulas.u16.qacc.ld.ip", 4, 0xF077000E, 0xF005000E, [
            Q(19, 24, 25), A(4, 5, 6, 7), Imm(16, true, 8, 9, 10, 11, 26, 27), Q(14, 15, 0), Q(23, 12, 13)]),
        new(PieOp.VMULAS_U16_QACC_LD_IP_QUP, "ee.vmulas.u16.qacc.ld.ip.qup", 4, 0xF000000E, 0x5000000E, [
            Q(19, 24, 25), A(4, 5, 6, 7), Imm(16, true, 8, 9, 10, 11, 26, 27), Q(14, 15, 0), Q(23, 12, 13),
            Q(20, 21, 22), Q(16, 17, 18)]),
        new(PieOp.VMULAS_U16_QACC_LD_XP, "ee.vmulas.u16.qacc.ld.xp", 4, 0xFC77000E, 0xF015000E, [
            Q(19, 24, 25), A(4, 5, 6, 7), A(8, 9, 10, 11), Q(14, 15, 0), Q(23, 12, 13)]),
        new(PieOp.VMULAS_U16_QACC_LD_XP_QUP, "ee.vmulas.u16.qacc.ld.xp.qup", 4, 0xFC00000E, 0xC400000E, [
            Q(19, 24, 25), A(4, 5, 6, 7), A(8, 9, 10, 11), Q(14, 15, 0), Q(23, 12, 13), Q(20, 21, 22), Q(16, 17, 18)]),
        new(PieOp.VMULAS_U16_QACC_LDBC_INCP, "ee.vmulas.u16.qacc.ldbc.incp", 3, 0xEF000F, 0xC70004, [
            Q(13, 15, 20), A(4, 5, 6, 7), Q(8, 9, 10), Q(11, 12, 14)]),
        new(PieOp.VMULAS_U16_QACC_LDBC_INCP_QUP, "ee.vmulas.u16.qacc.ldbc.incp.qup", 4, 0xFC000F0E, 0xE0000A0E, [
            Q(19, 24, 25), A(4, 5, 6, 7), Q(14, 15, 0), Q(23, 12, 13), Q(20, 21, 22), Q(16, 17, 18)]),
        new(PieOp.VMULAS_U8_ACCX, "ee.vmulas.u8.accx", 3, 0xFFA0FF, 0xA00C4, [Q(8, 9, 10), Q(11, 12, 14)]),
        new(PieOp.VMULAS_U8_ACCX_LD_IP, "ee.vmulas.u8.accx.ld.ip", 4, 0xF077000E, 0xF006000E, [
            Q(19, 24, 25), A(4, 5, 6, 7), Imm(16, true, 8, 9, 10, 11, 26, 27), Q(14, 15, 0), Q(23, 12, 13)]),
        new(PieOp.VMULAS_U8_ACCX_LD_IP_QUP, "ee.vmulas.u8.accx.ld.ip.qup", 4, 0xF000000E, 0x6000000E, [
            Q(19, 24, 25), A(4, 5, 6, 7), Imm(16, true, 8, 9, 10, 11, 26, 27), Q(14, 15, 0), Q(23, 12, 13),
            Q(20, 21, 22), Q(16, 17, 18)]),
        new(PieOp.VMULAS_U8_ACCX_LD_XP, "ee.vmulas.u8.accx.ld.xp", 4, 0xFC77000E, 0xF016000E, [
            Q(19, 24, 25), A(4, 5, 6, 7), A(8, 9, 10, 11), Q(14, 15, 0), Q(23, 12, 13)]),
        new(PieOp.VMULAS_U8_ACCX_LD_XP_QUP, "ee.vmulas.u8.accx.ld.xp.qup", 4, 0xFC00000E, 0xC800000E, [
            Q(19, 24, 25), A(4, 5, 6, 7), A(8, 9, 10, 11), Q(14, 15, 0), Q(23, 12, 13), Q(20, 21, 22), Q(16, 17, 18)]),
        new(PieOp.VMULAS_U8_QACC, "ee.vmulas.u8.qacc", 3, 0xFFA0FF, 0xA20C4, [Q(8, 9, 10), Q(11, 12, 14)]),
        new(PieOp.VMULAS_U8_QACC_LD_IP, "ee.vmulas.u8.qacc.ld.ip", 4, 0xF077000E, 0xF007000E, [
            Q(19, 24, 25), A(4, 5, 6, 7), Imm(16, true, 8, 9, 10, 11, 26, 27), Q(14, 15, 0), Q(23, 12, 13)]),
        new(PieOp.VMULAS_U8_QACC_LD_IP_QUP, "ee.vmulas.u8.qacc.ld.ip.qup", 4, 0xF000000E, 0x7000000E, [
            Q(19, 24, 25), A(4, 5, 6, 7), Imm(16, true, 8, 9, 10, 11, 26, 27), Q(14, 15, 0), Q(23, 12, 13),
            Q(20, 21, 22), Q(16, 17, 18)]),
        new(PieOp.VMULAS_U8_QACC_LD_XP, "ee.vmulas.u8.qacc.ld.xp", 4, 0xFC77000E, 0xF017000E, [
            Q(19, 24, 25), A(4, 5, 6, 7), A(8, 9, 10, 11), Q(14, 15, 0), Q(23, 12, 13)]),
        new(PieOp.VMULAS_U8_QACC_LD_XP_QUP, "ee.vmulas.u8.qacc.ld.xp.qup", 4, 0xFC00000E, 0xCC00000E, [
            Q(19, 24, 25), A(4, 5, 6, 7), A(8, 9, 10, 11), Q(14, 15, 0), Q(23, 12, 13), Q(20, 21, 22), Q(16, 17, 18)]),
        new(PieOp.VMULAS_U8_QACC_LDBC_INCP, "ee.vmulas.u8.qacc.ldbc.incp", 3, 0xEF000F, 0xE70004, [
            Q(13, 15, 20), A(4, 5, 6, 7), Q(8, 9, 10), Q(11, 12, 14)]),
        new(PieOp.VMULAS_U8_QACC_LDBC_INCP_QUP, "ee.vmulas.u8.qacc.ldbc.incp.qup", 4, 0xFC000F0E, 0xE0000B0E, [
            Q(19, 24, 25), A(4, 5, 6, 7), Q(14, 15, 0), Q(23, 12, 13), Q(20, 21, 22), Q(16, 17, 18)]),
        new(PieOp.VPRELU_S16, "ee.vprelu.s16", 3, 0xCF200F, 0x8C0004, [
            Q(15, 20, 21), Q(8, 9, 10), Q(11, 12, 14), A(4, 5, 6, 7)]),
        new(PieOp.VPRELU_S8, "ee.vprelu.s8", 3, 0xCF200F, 0x8C2004, [
            Q(15, 20, 21), Q(8, 9, 10), Q(11, 12, 14), A(4, 5, 6, 7)]),
        new(PieOp.VRELU_S16, "ee.vrelu.s16", 3, 0xCF700F, 0xCD1004, [Q(15, 20, 21), A(8, 9, 10, 11), A(4, 5, 6, 7)]),
        new(PieOp.VRELU_S8, "ee.vrelu.s8", 3, 0xCF700F, 0xCD5004, [Q(15, 20, 21), A(8, 9, 10, 11), A(4, 5, 6, 7)]),
        new(PieOp.VSL_32, "ee.vsl.32", 3, 0xCF7F8F, 0xCD3F04, [Q(4, 5, 6), Q(15, 20, 21)]),
        new(PieOp.VSMULAS_S16_QACC, "ee.vsmulas.s16.qacc", 3, 0xCF20FF, 0x8E20C4, [
            Q(8, 9, 10), Q(11, 12, 14), Imm(1, false, 15, 20, 21)]),
        new(PieOp.VSMULAS_S16_QACC_LD_INCP, "ee.vsmulas.s16.qacc.ld.incp", 4, 0xFC700F0E, 0xE0700C0E, [
            Q(19, 24, 25), A(4, 5, 6, 7), Q(14, 15, 0), Q(23, 12, 13), Imm(1, false, 16, 17, 18)]),
        new(PieOp.VSMULAS_S8_QACC, "ee.vsmulas.s8.qacc", 3, 0xCF20EF, 0x8E0044, [
            Q(8, 9, 10), Q(11, 12, 14), Imm(1, false, 4, 15, 20, 21)]),
        new(PieOp.VSMULAS_S8_QACC_LD_INCP, "ee.vsmulas.s8.qacc.ld.incp", 4, 0xFC600F0E, 0xE0200C0E, [
            Q(19, 24, 25), A(4, 5, 6, 7), Q(14, 15, 0), Q(23, 12, 13), Imm(1, false, 20, 16, 17, 18)]),
        new(PieOp.VSR_32, "ee.vsr.32", 3, 0xCF7F8F, 0xCD3F84, [Q(4, 5, 6), Q(15, 20, 21)]),
        new(PieOp.VST_128_IP, "ee.vst.128.ip", 3, 0x8F000F, 0x8A0004, [
            Q(15, 20, 21), A(4, 5, 6, 7), Imm(16, true, 8, 9, 10, 11, 12, 13, 14, 22)]),
        new(PieOp.VST_128_XP, "ee.vst.128.xp", 3, 0xCF700F, 0x8D7004, [Q(15, 20, 21), A(4, 5, 6, 7), A(8, 9, 10, 11)]),
        new(PieOp.VST_H_64_IP, "ee.vst.h.64.ip", 3, 0x8F000F, 0x8B0004, [
            Q(15, 20, 21), A(4, 5, 6, 7), Imm(8, true, 8, 9, 10, 11, 12, 13, 14, 22)]),
        new(PieOp.VST_H_64_XP, "ee.vst.h.64.xp", 3, 0xCF700F, 0xCD0004, [
            Q(15, 20, 21), A(4, 5, 6, 7), A(8, 9, 10, 11)]),
        new(PieOp.VST_L_64_IP, "ee.vst.l.64.ip", 3, 0x8F000F, 0x840004, [
            Q(15, 20, 21), A(4, 5, 6, 7), Imm(8, true, 8, 9, 10, 11, 12, 13, 14, 22)]),
        new(PieOp.VST_L_64_XP, "ee.vst.l.64.xp", 3, 0xCF700F, 0xCD4004, [
            Q(15, 20, 21), A(4, 5, 6, 7), A(8, 9, 10, 11)]),
        new(PieOp.VSUBS_S16, "ee.vsubs.s16", 3, 0xCF20FF, 0x8E20D4, [Q(15, 20, 21), Q(8, 9, 10), Q(11, 12, 14)]),
        new(PieOp.VSUBS_S16_LD_INCP, "ee.vsubs.s16.ld.incp", 4, 0xFC700F0E, 0xE0400D0E, [
            Q(19, 24, 25), A(4, 5, 6, 7), Q(16, 17, 18), Q(14, 15, 0), Q(23, 12, 13)]),
        new(PieOp.VSUBS_S16_ST_INCP, "ee.vsubs.s16.st.incp", 4, 0xFF080F0E, 0xE808010E, [
            Q(20, 21, 22), A(4, 5, 6, 7), Q(16, 17, 18), Q(14, 15, 0), Q(23, 12, 13)]),
        new(PieOp.VSUBS_S32, "ee.vsubs.s32", 3, 0xCF20FF, 0x8E20E4, [Q(15, 20, 21), Q(8, 9, 10), Q(11, 12, 14)]),
        new(PieOp.VSUBS_S32_LD_INCP, "ee.vsubs.s32.ld.incp", 4, 0xFC700F0E, 0xE0500D0E, [
            Q(19, 24, 25), A(4, 5, 6, 7), Q(16, 17, 18), Q(14, 15, 0), Q(23, 12, 13)]),
        new(PieOp.VSUBS_S32_ST_INCP, "ee.vsubs.s32.st.incp", 4, 0xFF080F0E, 0xE808020E, [
            Q(20, 21, 22), A(4, 5, 6, 7), Q(16, 17, 18), Q(14, 15, 0), Q(23, 12, 13)]),
        new(PieOp.VSUBS_S8, "ee.vsubs.s8", 3, 0xCF20FF, 0x8E20F4, [Q(15, 20, 21), Q(8, 9, 10), Q(11, 12, 14)]),
        new(PieOp.VSUBS_S8_LD_INCP, "ee.vsubs.s8.ld.incp", 4, 0xFC700F0E, 0xE0600D0E, [
            Q(19, 24, 25), A(4, 5, 6, 7), Q(16, 17, 18), Q(14, 15, 0), Q(23, 12, 13)]),
        new(PieOp.VSUBS_S8_ST_INCP, "ee.vsubs.s8.st.incp", 4, 0xFF080F0E, 0xE808030E, [
            Q(20, 21, 22), A(4, 5, 6, 7), Q(16, 17, 18), Q(14, 15, 0), Q(23, 12, 13)]),
        new(PieOp.VUNZIP_16, "ee.vunzip.16", 3, 0xCF0FFF, 0xCC0384, [Q(12, 13, 14), Q(15, 20, 21)]),
        new(PieOp.VUNZIP_32, "ee.vunzip.32", 3, 0xCF0FFF, 0xCC0394, [Q(12, 13, 14), Q(15, 20, 21)]),
        new(PieOp.VUNZIP_8, "ee.vunzip.8", 3, 0xCF0FFF, 0xCC03A4, [Q(12, 13, 14), Q(15, 20, 21)]),
        new(PieOp.VZIP_16, "ee.vzip.16", 3, 0xCF0FFF, 0xCC03B4, [Q(12, 13, 14), Q(15, 20, 21)]),
        new(PieOp.VZIP_32, "ee.vzip.32", 3, 0xCF0FFF, 0xCC03C4, [Q(12, 13, 14), Q(15, 20, 21)]),
        new(PieOp.VZIP_8, "ee.vzip.8", 3, 0xCF0FFF, 0xCC03D4, [Q(12, 13, 14), Q(15, 20, 21)]),
        new(PieOp.WR_MASK_GPIO_OUT, "ee.wr_mask_gpio_out", 3, 0xFFF00F, 0x724004, [A(4, 5, 6, 7), A(8, 9, 10, 11)]),
        new(PieOp.XORQ, "ee.xorq", 3, 0xCF730F, 0xCD3104, [Q(15, 20, 21), Q(4, 6, 7), Q(5, 10, 11)]),
        new(PieOp.ZERO_ACCX, "ee.zero.accx", 3, 0xFFFFFF, 0x250804, []),
        new(PieOp.ZERO_Q, "ee.zero.q", 3, 0xCF7FFF, 0xCD7FA4, [Q(15, 20, 21)]),
        new(PieOp.ZERO_QACC, "ee.zero.qacc", 3, 0xFFFFFF, 0x250844, []),
        new(PieOp.LD_QR, "ld.qr", 3, 0xCF700F, 0xCD2004, [Q(15, 20, 21), A(4, 5, 6, 7), Imm(16, true, 8, 9, 10, 11)]),
        new(PieOp.MV_QR, "mv.qr", 3, 0xCF73DF, 0x8F0004, [Q(15, 20, 21), Q(5, 10, 11)]),
        new(PieOp.ST_QR, "st.qr", 3, 0xCF700F, 0xCD6004, [Q(15, 20, 21), A(4, 5, 6, 7), Imm(16, true, 8, 9, 10, 11)]),
    ];

    static XtensaPie()
    {
        for (int n = 0; Encodings.Length > n; ++n)
            if ((int)Encodings[n].Op != n) throw new InvalidOperationException("PIE table out of order");
    }

    /// <summary>The PIE instruction in <paramref name="word"/>, whose length is <paramref name="length"/> bytes, or
    /// null if it is not one.</summary>
    public static PieEncoding? Find(uint word, int length)
    {
        if (3 == length) word &= 0xFF_FFFF;
        foreach (var encoding in Encodings)
            if (length == encoding.Length && encoding.Match == (word & encoding.Mask)) return encoding;
        return null;
    }
}
