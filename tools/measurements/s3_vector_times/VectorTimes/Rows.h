// SPDX-License-Identifier: MIT
// Copyright (c) 2026 Brian Fiegel.

// Written by gen.py.
MEASURE(m0, "", "", 1)
MEASURE(m1, "", "_nop", 32)
MEASURE(m2, "", "ee.zero.q q0", 32)
MEASURE(m3, "", "ee.vld.128.ip q0,%2,0", 32)
MEASURE(m4, "", "ee.vst.128.ip q0,%2,0", 32)
MEASURE(m5, "", "ee.vld.l.64.ip q0,%2,0", 32)
MEASURE(m6, "", "ee.vst.l.64.ip q0,%2,0", 32)
MEASURE(m7, "", "ee.vldbc.16.ip q0,%2,0", 32)
MEASURE(m8, "", "ee.vldbc.32 q0,%2", 32)
MEASURE(m9, "mov a8,%2\n", "ee.vldhbc.16.incp q0,q1,a8", 32)
MEASURE(m10, "", "ee.ldf.128.ip f3,f2,f1,f0,%2,0", 32)
MEASURE(m11, "", "ee.ldf.64.ip f1,f0,%2,0", 32)
MEASURE(m12, "", "ee.stf.128.ip f3,f2,f1,f0,%2,0", 32)
MEASURE(m13, "", "ee.vadds.s16 q1,q0,q2", 32)
MEASURE(m14, "", "ee.vadds.s16 q1,q1,q2", 32)
MEASURE(m15, "", "ee.vmul.s16 q1,q0,q2", 32)
MEASURE(m16, "", "ee.vmul.s16 q1,q1,q2", 32)
MEASURE(m17, "", "ee.vmulas.s16.accx q0,q2", 32)
MEASURE(m18, "", "ee.vmulas.s8.accx q0,q2", 32)
MEASURE(m19, "", "ee.vmulas.s16.qacc q0,q2", 32)
MEASURE(m20, "", "ee.vsmulas.s16.qacc q0,q2,1", 32)
MEASURE(m21, "", "ee.cmul.s16 q1,q0,q2,0", 32)
MEASURE(m22, "", "ee.cmul.s16 q1,q1,q2,0", 32)
MEASURE(m23, "", "ee.vrelu.s16 q0,%3,%4", 32)
MEASURE(m24, "", "ee.vprelu.s16 q1,q0,q2,%4", 32)
MEASURE(m25, "", "ee.vcmp.gt.s16 q1,q0,q2", 32)
MEASURE(m26, "", "ee.vmax.s16 q1,q1,q2", 32)
MEASURE(m27, "", "ee.orq q1,q1,q2", 32)
MEASURE(m28, "", "ee.vsr.32 q1,q1", 32)
MEASURE(m29, "", "ee.src.q q1,q0,q2", 32)
MEASURE(m30, "", "ee.src.q.qup q1,q0,q2", 32)
MEASURE(m31, "", "ee.vzip.16 q0,q1", 32)
MEASURE(m32, "", "ee.vunzip.16 q0,q1", 32)
MEASURE(m33, "", "ee.movi.32.a q0,a8,1", 32)
MEASURE(m34, "", "ee.movi.32.q q0,%4,1", 32)
MEASURE(m35, "", "ee.srs.accx a8,%4,0", 32)
MEASURE(m36, "", "ee.srcmb.s16.qacc q1,%4,0", 32)
MEASURE(m37, "", "ee.zero.accx", 32)
MEASURE(m38, "", "ee.zero.qacc", 32)
MEASURE(m39, "", "ee.mov.s16.qacc q0", 32)
MEASURE(m40, "", "ee.ldqa.s16.128.ip %2,0", 32)
MEASURE(m41, "", "ee.ld.accx.ip %2,0", 32)
MEASURE(m42, "", "ee.st.accx.ip %2,0", 32)
MEASURE(m43, "", "ee.ld.qacc_h.l.128.ip %2,0", 32)
MEASURE(m44, "", "ee.st.qacc_h.l.128.ip %2,0", 32)
MEASURE(m45, "", "ee.fft.r2bf.s16 q3,q4,q0,q1,0", 32)
MEASURE(m46, "movi a8,0\n", "ee.fft.cmul.s16.ld.xp q0,%2,a8,q3,q1,q2,0", 32)
MEASURE(m47, "", "ee.bitrev q0,a8", 32)
MEASURE(m48, "", "ee.clr_bit_gpio_out 0", 32)
MEASURE(m49, "", "ee.get_gpio_in a8", 32)
MEASURE(m50, "", "wur.sar_byte %4", 32)
MEASURE(m51, "", "rur.accx_0 a8", 32)
MEASURE(m52, "", "wsr.sar %4", 32)
MEASURE(m53, "", "ee.vmulas.s16.accx.ld.ip q3,%2,0,q0,q2", 32)
MEASURE(m54, "", "ee.vmulas.s16.accx.ld.ip.qup q3,%2,0,q0,q2,q1,q4", 32)
MEASURE(m55, "mov a8,%2\n", "ee.vadds.s16.ld.incp q3,a8,q1,q0,q2", 32)
MEASURE(m56, "mov a8,%2\n", "ee.vadds.s16.st.incp q3,a8,q1,q0,q2", 32)
MEASURE(m57, "", "ee.vld.128.ip q0,%2,0\n ee.vadds.s16 q1,q0,q2", 32)
MEASURE(m58, "", "ee.vld.128.ip q0,%2,0\n _nop\n ee.vadds.s16 q1,q0,q2", 32)
MEASURE(m59, "", "ee.vld.128.ip q0,%2,0\n _nop\n _nop\n ee.vadds.s16 q1,q0,q2", 32)
MEASURE(m60, "", "ee.vld.128.ip q0,%2,0\n ee.vmul.s16 q1,q0,q2", 32)
MEASURE(m61, "", "ee.vld.128.ip q0,%2,0\n _nop\n ee.vmul.s16 q1,q0,q2", 32)
MEASURE(m62, "", "ee.vld.128.ip q0,%2,0\n _nop\n _nop\n ee.vmul.s16 q1,q0,q2", 32)
MEASURE(m63, "", "ee.vld.128.ip q0,%2,0\n ee.vmulas.s16.accx q0,q2", 32)
MEASURE(m64, "", "ee.vld.128.ip q0,%2,0\n _nop\n ee.vmulas.s16.accx q0,q2", 32)
MEASURE(m65, "", "ee.vld.128.ip q0,%2,0\n _nop\n _nop\n ee.vmulas.s16.accx q0,q2", 32)
MEASURE(m66, "", "ee.vld.128.ip q0,%2,0\n ee.vst.128.ip q0,%2,16", 32)
MEASURE(m67, "", "ee.vld.128.ip q0,%2,0\n _nop\n ee.vst.128.ip q0,%2,16", 32)
MEASURE(m68, "", "ee.vld.128.ip q0,%2,0\n _nop\n _nop\n ee.vst.128.ip q0,%2,16", 32)
MEASURE(m69, "", "ee.vld.128.ip q0,%2,0\n ee.orq q1,q0,q2", 32)
MEASURE(m70, "", "ee.vld.128.ip q0,%2,0\n _nop\n ee.orq q1,q0,q2", 32)
MEASURE(m71, "", "ee.vld.128.ip q0,%2,0\n _nop\n _nop\n ee.orq q1,q0,q2", 32)
MEASURE(m72, "", "ee.vld.128.ip q0,%2,0\n ee.movi.32.a q0,a8,1", 32)
MEASURE(m73, "", "ee.vld.128.ip q0,%2,0\n _nop\n ee.movi.32.a q0,a8,1", 32)
MEASURE(m74, "", "ee.vld.128.ip q0,%2,0\n _nop\n _nop\n ee.movi.32.a q0,a8,1", 32)
MEASURE(m75, "", "ee.vld.128.ip q0,%2,0\n ee.src.q q1,q0,q2", 32)
MEASURE(m76, "", "ee.vld.128.ip q0,%2,0\n _nop\n ee.src.q q1,q0,q2", 32)
MEASURE(m77, "", "ee.vld.128.ip q0,%2,0\n _nop\n _nop\n ee.src.q q1,q0,q2", 32)
MEASURE(m78, "", "ee.vld.128.ip q0,%2,0\n ee.vzip.16 q0,q1", 32)
MEASURE(m79, "", "ee.vld.128.ip q0,%2,0\n _nop\n ee.vzip.16 q0,q1", 32)
MEASURE(m80, "", "ee.vld.128.ip q0,%2,0\n _nop\n _nop\n ee.vzip.16 q0,q1", 32)
MEASURE(m81, "", "ee.vldbc.16.ip q0,%2,0\n ee.vmul.s16 q1,q0,q2", 32)
MEASURE(m82, "", "ee.vldbc.16.ip q0,%2,0\n _nop\n ee.vmul.s16 q1,q0,q2", 32)
MEASURE(m83, "", "ee.vldbc.16.ip q0,%2,0\n _nop\n _nop\n ee.vmul.s16 q1,q0,q2", 32)
MEASURE(m84, "", "ee.vadds.s16 q0,q3,q4\n ee.vmul.s16 q1,q0,q2", 32)
MEASURE(m85, "", "ee.vadds.s16 q0,q3,q4\n _nop\n ee.vmul.s16 q1,q0,q2", 32)
MEASURE(m86, "", "ee.vadds.s16 q0,q3,q4\n _nop\n _nop\n ee.vmul.s16 q1,q0,q2", 32)
MEASURE(m87, "", "ee.vadds.s16 q0,q3,q4\n ee.vst.128.ip q0,%2,0", 32)
MEASURE(m88, "", "ee.vadds.s16 q0,q3,q4\n _nop\n ee.vst.128.ip q0,%2,0", 32)
MEASURE(m89, "", "ee.vadds.s16 q0,q3,q4\n _nop\n _nop\n ee.vst.128.ip q0,%2,0", 32)
MEASURE(m90, "", "ee.vadds.s16 q0,q3,q4\n ee.movi.32.a q0,a8,1", 32)
MEASURE(m91, "", "ee.vadds.s16 q0,q3,q4\n _nop\n ee.movi.32.a q0,a8,1", 32)
MEASURE(m92, "", "ee.vadds.s16 q0,q3,q4\n _nop\n _nop\n ee.movi.32.a q0,a8,1", 32)
MEASURE(m93, "", "ee.vmul.s16 q1,q0,q2\n ee.vadds.s16 q3,q1,q2", 32)
MEASURE(m94, "", "ee.vmul.s16 q1,q0,q2\n _nop\n ee.vadds.s16 q3,q1,q2", 32)
MEASURE(m95, "", "ee.vmul.s16 q1,q0,q2\n _nop\n _nop\n ee.vadds.s16 q3,q1,q2", 32)
MEASURE(m96, "", "ee.vmul.s16 q1,q0,q2\n ee.vmul.s16 q3,q1,q2", 32)
MEASURE(m97, "", "ee.vmul.s16 q1,q0,q2\n _nop\n ee.vmul.s16 q3,q1,q2", 32)
MEASURE(m98, "", "ee.vmul.s16 q1,q0,q2\n _nop\n _nop\n ee.vmul.s16 q3,q1,q2", 32)
MEASURE(m99, "", "ee.vmul.s16 q1,q0,q2\n ee.vst.128.ip q1,%2,0", 32)
MEASURE(m100, "", "ee.vmul.s16 q1,q0,q2\n _nop\n ee.vst.128.ip q1,%2,0", 32)
MEASURE(m101, "", "ee.vmul.s16 q1,q0,q2\n _nop\n _nop\n ee.vst.128.ip q1,%2,0", 32)
MEASURE(m102, "", "ee.vmul.s16 q1,q0,q2\n ee.movi.32.a q1,a8,1", 32)
MEASURE(m103, "", "ee.vmul.s16 q1,q0,q2\n _nop\n ee.movi.32.a q1,a8,1", 32)
MEASURE(m104, "", "ee.vmul.s16 q1,q0,q2\n _nop\n _nop\n ee.movi.32.a q1,a8,1", 32)
MEASURE(m105, "", "ee.vcmp.gt.s16 q1,q0,q2\n ee.andq q3,q1,q2", 32)
MEASURE(m106, "", "ee.vcmp.gt.s16 q1,q0,q2\n _nop\n ee.andq q3,q1,q2", 32)
MEASURE(m107, "", "ee.vcmp.gt.s16 q1,q0,q2\n _nop\n _nop\n ee.andq q3,q1,q2", 32)
MEASURE(m108, "", "ee.cmul.s16 q1,q0,q2,0\n ee.vadds.s16 q3,q1,q2", 32)
MEASURE(m109, "", "ee.cmul.s16 q1,q0,q2,0\n _nop\n ee.vadds.s16 q3,q1,q2", 32)
MEASURE(m110, "", "ee.cmul.s16 q1,q0,q2,0\n _nop\n _nop\n ee.vadds.s16 q3,q1,q2", 32)
MEASURE(m111, "", "ee.fft.r2bf.s16 q3,q4,q0,q1,0\n ee.vadds.s16 q5,q3,q2", 32)
MEASURE(m112, "", "ee.fft.r2bf.s16 q3,q4,q0,q1,0\n _nop\n ee.vadds.s16 q5,q3,q2", 32)
MEASURE(m113, "", "ee.fft.r2bf.s16 q3,q4,q0,q1,0\n _nop\n _nop\n ee.vadds.s16 q5,q3,q2", 32)
MEASURE(m114, "", "ee.srcmb.s16.qacc q1,%4,0\n ee.vadds.s16 q3,q1,q2", 32)
MEASURE(m115, "", "ee.srcmb.s16.qacc q1,%4,0\n _nop\n ee.vadds.s16 q3,q1,q2", 32)
MEASURE(m116, "", "ee.srcmb.s16.qacc q1,%4,0\n _nop\n _nop\n ee.vadds.s16 q3,q1,q2", 32)
MEASURE(m117, "", "ee.vmulas.s16.accx q0,q2\n ee.srs.accx a8,%4,0", 32)
MEASURE(m118, "", "ee.vmulas.s16.accx q0,q2\n _nop\n ee.srs.accx a8,%4,0", 32)
MEASURE(m119, "", "ee.vmulas.s16.accx q0,q2\n _nop\n _nop\n ee.srs.accx a8,%4,0", 32)
MEASURE(m120, "", "ee.vmulas.s16.accx q0,q2\n _nop\n _nop\n _nop\n ee.srs.accx a8,%4,0", 32)
MEASURE(m121, "", "ee.vmulas.s16.qacc q0,q2\n ee.srcmb.s16.qacc q1,%4,0", 32)
MEASURE(m122, "", "ee.vmulas.s16.qacc q0,q2\n _nop\n ee.srcmb.s16.qacc q1,%4,0", 32)
MEASURE(m123, "", "ee.vmulas.s16.qacc q0,q2\n _nop\n _nop\n ee.srcmb.s16.qacc q1,%4,0", 32)
MEASURE(m124, "", "ee.vmulas.s16.qacc q0,q2\n _nop\n _nop\n _nop\n ee.srcmb.s16.qacc q1,%4,0", 32)
MEASURE(m125, "", "ee.vmulas.s16.accx q0,q2\n rur.accx_0 a8", 32)
MEASURE(m126, "", "ee.vmulas.s16.accx q0,q2\n _nop\n rur.accx_0 a8", 32)
MEASURE(m127, "", "ee.vmulas.s16.accx q0,q2\n _nop\n _nop\n rur.accx_0 a8", 32)
MEASURE(m128, "", "ee.vmulas.s16.accx q0,q2\n _nop\n _nop\n _nop\n rur.accx_0 a8", 32)
MEASURE(m129, "", "ee.vmulas.s16.accx q0,q2\n ee.st.accx.ip %2,0", 32)
MEASURE(m130, "", "ee.vmulas.s16.accx q0,q2\n _nop\n ee.st.accx.ip %2,0", 32)
MEASURE(m131, "", "ee.vmulas.s16.accx q0,q2\n _nop\n _nop\n ee.st.accx.ip %2,0", 32)
MEASURE(m132, "", "ee.vmulas.s16.qacc q0,q2\n ee.st.qacc_h.l.128.ip %2,0", 32)
MEASURE(m133, "", "ee.vmulas.s16.qacc q0,q2\n _nop\n ee.st.qacc_h.l.128.ip %2,0", 32)
MEASURE(m134, "", "ee.vmulas.s16.qacc q0,q2\n _nop\n _nop\n ee.st.qacc_h.l.128.ip %2,0", 32)
MEASURE(m135, "", "ee.zero.accx\n ee.vmulas.s16.accx q0,q2", 32)
MEASURE(m136, "", "ee.zero.accx\n _nop\n ee.vmulas.s16.accx q0,q2", 32)
MEASURE(m137, "", "ee.zero.accx\n _nop\n _nop\n ee.vmulas.s16.accx q0,q2", 32)
MEASURE(m138, "", "ee.ld.accx.ip %2,0\n ee.vmulas.s16.accx q0,q2", 32)
MEASURE(m139, "", "ee.ld.accx.ip %2,0\n _nop\n ee.vmulas.s16.accx q0,q2", 32)
MEASURE(m140, "", "ee.ld.accx.ip %2,0\n _nop\n _nop\n ee.vmulas.s16.accx q0,q2", 32)
MEASURE(m141, "", "ee.srs.accx a8,%4,0\n add a9,a8,a8", 32)
MEASURE(m142, "", "ee.srs.accx a8,%4,0\n _nop\n add a9,a8,a8", 32)
MEASURE(m143, "", "ee.srs.accx a8,%4,0\n _nop\n _nop\n add a9,a8,a8", 32)
MEASURE(m144, "", "ee.movi.32.a q0,a8,1\n add a9,a8,a8", 32)
MEASURE(m145, "", "ee.movi.32.a q0,a8,1\n _nop\n add a9,a8,a8", 32)
MEASURE(m146, "", "ee.movi.32.a q0,a8,1\n _nop\n _nop\n add a9,a8,a8", 32)
MEASURE(m147, "", "ee.movi.32.q q0,%4,1\n ee.vadds.s16 q1,q0,q2", 32)
MEASURE(m148, "", "ee.movi.32.q q0,%4,1\n _nop\n ee.vadds.s16 q1,q0,q2", 32)
MEASURE(m149, "", "ee.movi.32.q q0,%4,1\n _nop\n _nop\n ee.vadds.s16 q1,q0,q2", 32)
MEASURE(m150, "", "ee.vld.128.ip q0,%2,0\n l32i a8,%2,0", 32)
MEASURE(m151, "", "ee.vld.128.ip q0,%2,0\n _nop\n l32i a8,%2,0", 32)
MEASURE(m152, "", "ee.vld.128.ip q0,%2,0\n _nop\n _nop\n l32i a8,%2,0", 32)
MEASURE(m153, "s32i %2,%2,0\n", "l32i a8,%2,0\n ee.vld.128.ip q0,a8,0", 32)
MEASURE(m154, "s32i %2,%2,0\n", "l32i a8,%2,0\n _nop\n ee.vld.128.ip q0,a8,0", 32)
MEASURE(m155, "s32i %2,%2,0\n", "l32i a8,%2,0\n _nop\n _nop\n ee.vld.128.ip q0,a8,0", 32)
MEASURE(m156, "", "l32i a8,%2,0\n ee.movi.32.q q0,a8,1", 32)
MEASURE(m157, "", "l32i a8,%2,0\n _nop\n ee.movi.32.q q0,a8,1", 32)
MEASURE(m158, "", "l32i a8,%2,0\n _nop\n _nop\n ee.movi.32.q q0,a8,1", 32)
MEASURE(m159, "", "addi a8,%2,0\n ee.vld.128.ip q0,a8,0", 32)
MEASURE(m160, "", "addi a8,%2,0\n _nop\n ee.vld.128.ip q0,a8,0", 32)
MEASURE(m161, "", "addi a8,%2,0\n _nop\n _nop\n ee.vld.128.ip q0,a8,0", 32)
MEASURE(m162, "", "wsr.sar %4\n ee.vmul.s16 q1,q0,q2", 32)
MEASURE(m163, "", "wsr.sar %4\n _nop\n ee.vmul.s16 q1,q0,q2", 32)
MEASURE(m164, "", "wsr.sar %4\n _nop\n _nop\n ee.vmul.s16 q1,q0,q2", 32)
MEASURE(m165, "", "wsr.sar %4\n ee.vsr.32 q1,q0", 32)
MEASURE(m166, "", "wsr.sar %4\n _nop\n ee.vsr.32 q1,q0", 32)
MEASURE(m167, "", "wsr.sar %4\n _nop\n _nop\n ee.vsr.32 q1,q0", 32)
MEASURE(m168, "", "wur.sar_byte %4\n ee.src.q q1,q0,q2", 32)
MEASURE(m169, "", "wur.sar_byte %4\n _nop\n ee.src.q q1,q0,q2", 32)
MEASURE(m170, "", "wur.sar_byte %4\n _nop\n _nop\n ee.src.q q1,q0,q2", 32)
MEASURE(m171, "", "ee.vmulas.s16.accx.ld.ip q3,%2,0,q0,q2\n ee.vadds.s16 q1,q3,q2", 32)
MEASURE(m172, "", "ee.vmulas.s16.accx.ld.ip q3,%2,0,q0,q2\n _nop\n ee.vadds.s16 q1,q3,q2", 32)
MEASURE(m173, "", "ee.vmulas.s16.accx.ld.ip q3,%2,0,q0,q2\n _nop\n _nop\n ee.vadds.s16 q1,q3,q2", 32)
MEASURE(m174, "mov a8,%2\n", "ee.vadds.s16.ld.incp q3,a8,q1,q0,q2\n ee.vmul.s16 q4,q1,q2", 32)
MEASURE(m175, "mov a8,%2\n", "ee.vadds.s16.ld.incp q3,a8,q1,q0,q2\n _nop\n ee.vmul.s16 q4,q1,q2", 32)
MEASURE(m176, "mov a8,%2\n", "ee.vadds.s16.ld.incp q3,a8,q1,q0,q2\n _nop\n _nop\n ee.vmul.s16 q4,q1,q2", 32)
MEASURE(m177, "", "ee.ldf.64.ip f1,f0,%2,0\n add.s f2,f0,f1", 32)
MEASURE(m178, "", "ee.ldf.64.ip f1,f0,%2,0\n _nop\n add.s f2,f0,f1", 32)
MEASURE(m179, "", "ee.ldf.64.ip f1,f0,%2,0\n _nop\n _nop\n add.s f2,f0,f1", 32)
MEASURE(m180, "", "add.s f0,f4,f5\n ee.stf.64.ip f1,f0,%2,0", 32)
MEASURE(m181, "", "add.s f0,f4,f5\n _nop\n ee.stf.64.ip f1,f0,%2,0", 32)
MEASURE(m182, "", "add.s f0,f4,f5\n _nop\n _nop\n ee.stf.64.ip f1,f0,%2,0", 32)
MEASURE(m183, "", "add.s f0,f4,f5\n _nop\n _nop\n _nop\n ee.stf.64.ip f1,f0,%2,0", 32)
MEASURE(m184, "", "ee.bitrev q0,a8\n ee.vadds.s16 q1,q0,q2", 32)
MEASURE(m185, "", "ee.bitrev q0,a8\n _nop\n ee.vadds.s16 q1,q0,q2", 32)
MEASURE(m186, "", "ee.bitrev q0,a8\n _nop\n _nop\n ee.vadds.s16 q1,q0,q2", 32)
MEASURE(m187, "", "ee.vadds.s16 q3,q4,q2\n ee.srcmb.s16.qacc q1,%4,0", 32)
MEASURE(m188, "", "ee.vadds.s16 q3,q4,q2\n _nop\n ee.srcmb.s16.qacc q1,%4,0", 32)
MEASURE(m189, "", "ee.vadds.s16 q3,q1,q2\n ee.srcmb.s16.qacc q1,%4,0", 32)
MEASURE(m190, "", "ee.vadds.s16 q3,q1,q2\n _nop\n ee.srcmb.s16.qacc q1,%4,0", 32)
MEASURE(m191, "", "ee.vadds.s16 q1,q3,q2\n ee.srcmb.s16.qacc q1,%4,0", 32)
MEASURE(m192, "", "ee.vadds.s16 q1,q3,q2\n _nop\n ee.srcmb.s16.qacc q1,%4,0", 32)
MEASURE(m193, "", "ee.orq q3,q1,q2\n ee.srcmb.s16.qacc q1,%4,0", 32)
MEASURE(m194, "", "ee.orq q3,q1,q2\n _nop\n ee.srcmb.s16.qacc q1,%4,0", 32)
MEASURE(m195, "", "ee.vst.128.ip q1,%2,0\n ee.srcmb.s16.qacc q1,%4,0", 32)
MEASURE(m196, "", "ee.vst.128.ip q1,%2,0\n _nop\n ee.srcmb.s16.qacc q1,%4,0", 32)
MEASURE(m197, "", "ee.mov.s16.qacc q0\n ee.srcmb.s16.qacc q1,%4,0", 32)
MEASURE(m198, "", "ee.mov.s16.qacc q0\n _nop\n ee.srcmb.s16.qacc q1,%4,0", 32)
MEASURE(m199, "", "ee.zero.qacc\n ee.srcmb.s16.qacc q1,%4,0", 32)
MEASURE(m200, "", "ee.zero.qacc\n _nop\n ee.srcmb.s16.qacc q1,%4,0", 32)
MEASURE(m201, "", "ee.ldqa.s16.128.ip %2,0\n ee.srcmb.s16.qacc q1,%4,0", 32)
MEASURE(m202, "", "ee.ldqa.s16.128.ip %2,0\n _nop\n ee.srcmb.s16.qacc q1,%4,0", 32)
MEASURE(m203, "", "ee.vsmulas.s16.qacc q0,q2,1\n ee.srcmb.s16.qacc q1,%4,0", 32)
MEASURE(m204, "", "ee.vsmulas.s16.qacc q0,q2,1\n _nop\n ee.srcmb.s16.qacc q1,%4,0", 32)
MEASURE(m205, "", "ee.ld.qacc_h.l.128.ip %2,0\n ee.srcmb.s16.qacc q1,%4,0", 32)
MEASURE(m206, "", "ee.ld.qacc_h.l.128.ip %2,0\n _nop\n ee.srcmb.s16.qacc q1,%4,0", 32)
MEASURE(m207, "", "ee.srcmb.s16.qacc q1,%4,0\n ee.vst.128.ip q1,%2,0", 32)
MEASURE(m208, "", "ee.srcmb.s16.qacc q1,%4,0\n _nop\n ee.vst.128.ip q1,%2,0", 32)
MEASURE(m209, "", "ee.srcmb.s16.qacc q1,%4,0\n ee.orq q3,q4,q2", 32)
MEASURE(m210, "", "ee.srcmb.s16.qacc q1,%4,0\n _nop\n ee.orq q3,q4,q2", 32)
MEASURE(m211, "", "ee.srs.accx a8,%4,0\n ee.vmulas.s16.accx q0,q2", 32)
MEASURE(m212, "", "ee.srs.accx a8,%4,0\n _nop\n ee.vmulas.s16.accx q0,q2", 32)
MEASURE(m213, "", "ee.ldqa.s16.128.ip %2,0\n ee.vmulas.s16.qacc q0,q2", 32)
MEASURE(m214, "", "ee.ldqa.s16.128.ip %2,0\n _nop\n ee.vmulas.s16.qacc q0,q2", 32)
MEASURE(m215, "", "ee.ld.qacc_h.l.128.ip %2,0\n ee.vmulas.s16.qacc q0,q2", 32)
MEASURE(m216, "", "ee.ld.qacc_h.l.128.ip %2,0\n _nop\n ee.vmulas.s16.qacc q0,q2", 32)
MEASURE(m217, "", "ee.ld.qacc_h.h.32.ip %2,0\n ee.vmulas.s16.qacc q0,q2", 32)
MEASURE(m218, "", "ee.ld.qacc_h.h.32.ip %2,0\n _nop\n ee.vmulas.s16.qacc q0,q2", 32)
MEASURE(m219, "", "ee.mov.s16.qacc q3\n ee.vmulas.s16.qacc q0,q2", 32)
MEASURE(m220, "", "ee.mov.s16.qacc q3\n _nop\n ee.vmulas.s16.qacc q0,q2", 32)
MEASURE(m221, "", "ee.vld.128.ip q2,%2,0\n ee.vmulas.s16.qacc q0,q2", 32)
MEASURE(m222, "", "ee.vld.128.ip q2,%2,0\n _nop\n ee.vmulas.s16.qacc q0,q2", 32)
MEASURE(m223, "", "ee.ld.accx.ip %2,0\n ee.srs.accx a8,%4,0", 32)
MEASURE(m224, "", "ee.ld.accx.ip %2,0\n _nop\n ee.srs.accx a8,%4,0", 32)
MEASURE(m225, "movi a8,0\n", "ee.fft.cmul.s16.ld.xp q5,%2,a8,q0,q1,q2,0\n ee.vadds.s16 q3,q0,q2", 32)
MEASURE(m226, "movi a8,0\n", "ee.fft.cmul.s16.ld.xp q5,%2,a8,q0,q1,q2,0\n _nop\n ee.vadds.s16 q3,q0,q2", 32)
MEASURE(m227, "mov a8,%2\n", "ee.fft.ams.s16.ld.incp q5,a8,q0,q3,q1,q2,q4,0\n ee.vadds.s16 q3,q0,q2", 32)
MEASURE(m228, "mov a8,%2\n", "ee.fft.ams.s16.ld.incp q5,a8,q0,q3,q1,q2,q4,0\n _nop\n ee.vadds.s16 q3,q0,q2", 32)
MEASURE(m229, "mov a8,%2\n", "ee.vprelu.s16 q0,q1,q2,%4\n ee.vadds.s16 q3,q0,q2", 32)
MEASURE(m230, "mov a8,%2\n", "ee.vprelu.s16 q0,q1,q2,%4\n _nop\n ee.vadds.s16 q3,q0,q2", 32)
MEASURE(m231, "mov a8,%2\n", "ee.vrelu.s16 q0,%3,%4\n ee.vadds.s16 q3,q0,q2", 32)
MEASURE(m232, "mov a8,%2\n", "ee.vrelu.s16 q0,%3,%4\n _nop\n ee.vadds.s16 q3,q0,q2", 32)
MEASURE(m233, "mov a8,%2\n", "ee.vmul.s16.ld.incp q5,a8,q0,q1,q2\n ee.vadds.s16 q3,q0,q2", 32)
MEASURE(m234, "mov a8,%2\n", "ee.vmul.s16.ld.incp q5,a8,q0,q1,q2\n _nop\n ee.vadds.s16 q3,q0,q2", 32)
MEASURE(m235, "mov a8,%2\n", "ee.vmul.s16.ld.incp q0,a8,q5,q1,q2\n ee.vadds.s16 q3,q0,q2", 32)
MEASURE(m236, "mov a8,%2\n", "ee.vmul.s16.ld.incp q0,a8,q5,q1,q2\n _nop\n ee.vadds.s16 q3,q0,q2", 32)
MEASURE(m237, "mov a8,%2\n", "ee.src.q.ld.ip q0,%2,0,q1,q2\n ee.vadds.s16 q3,q0,q2", 32)
MEASURE(m238, "mov a8,%2\n", "ee.src.q.ld.ip q0,%2,0,q1,q2\n _nop\n ee.vadds.s16 q3,q0,q2", 32)
MEASURE(m239, "movi a8,0\n", "ee.ldxq.32 q0,q1,%2,0,0\n ee.vadds.s16 q3,q0,q2", 32)
MEASURE(m240, "movi a8,0\n", "ee.ldxq.32 q0,q1,%2,0,0\n _nop\n ee.vadds.s16 q3,q0,q2", 32)
MEASURE(m241, "mov a8,%2\n", "ee.vld.h.64.ip q0,%2,0\n ee.vadds.s16 q3,q0,q2", 32)
MEASURE(m242, "mov a8,%2\n", "ee.vld.h.64.ip q0,%2,0\n _nop\n ee.vadds.s16 q3,q0,q2", 32)
MEASURE(m243, "mov a8,%2\n", "ee.movi.32.q q0,%4,1\n ee.vadds.s16 q3,q0,q2", 32)
MEASURE(m244, "mov a8,%2\n", "ee.movi.32.q q0,%4,1\n _nop\n ee.vadds.s16 q3,q0,q2", 32)
MEASURE(m245, "mov a8,%2\n", "mv.qr q0,q1\n ee.vadds.s16 q3,q0,q2", 32)
MEASURE(m246, "mov a8,%2\n", "mv.qr q0,q1\n _nop\n ee.vadds.s16 q3,q0,q2", 32)
MEASURE(m247, "mov a8,%2\n", "ee.vsl.32 q0,q1\n ee.vadds.s16 q3,q0,q2", 32)
MEASURE(m248, "mov a8,%2\n", "ee.vsl.32 q0,q1\n _nop\n ee.vadds.s16 q3,q0,q2", 32)
MEASURE(m249, "mov a8,%2\n", "ee.slci.2q q1,q0,3\n ee.vadds.s16 q3,q0,q2", 32)
MEASURE(m250, "mov a8,%2\n", "ee.slci.2q q1,q0,3\n _nop\n ee.vadds.s16 q3,q0,q2", 32)
MEASURE(m251, "mov a8,%2\n", "ee.vzip.16 q0,q1\n ee.vadds.s16 q3,q0,q2", 32)
MEASURE(m252, "mov a8,%2\n", "ee.vzip.16 q0,q1\n _nop\n ee.vadds.s16 q3,q0,q2", 32)
MEASURE(m253, "mov a8,%2\n", "ee.fft.ams.s16.ld.incp q5,a8,q3,q0,q1,q2,q4,0\n ee.vadds.s16 q3,q0,q2", 32)
MEASURE(m254, "mov a8,%2\n", "ee.fft.ams.s16.ld.incp q5,a8,q3,q0,q1,q2,q4,0\n _nop\n ee.vadds.s16 q3,q0,q2", 32)
MEASURE(m255, "", "ee.ld.ua_state.ip %2,0\n ee.src.q q1,q0,q2", 32)
MEASURE(m256, "", "ee.ld.ua_state.ip %2,0\n _nop\n ee.src.q q1,q0,q2", 32)
MEASURE(m257, "", "ee.get_gpio_in a8\n add a9,a8,a8", 32)
MEASURE(m258, "", "ee.get_gpio_in a8\n _nop\n add a9,a8,a8", 32)
MEASURE(m259, "", "rur.accx_0 a8\n add a9,a8,a8", 32)
MEASURE(m260, "", "rur.accx_0 a8\n _nop\n add a9,a8,a8", 32)
MEASURE(m261, "", "ee.vmul.s16 q1,q0,q2\n ee.vmax.s16 q1,q3,q4", 32)
MEASURE(m262, "", "ee.vmul.s16 q1,q0,q2\n _nop\n ee.vmax.s16 q1,q3,q4", 32)
MEASURE(m263, "", "l32i a8,%2,0\n ee.srs.accx a9,a8,0", 32)
MEASURE(m264, "", "l32i a8,%2,0\n _nop\n ee.srs.accx a9,a8,0", 32)
MEASURE(m265, "", "ee.ldf.128.ip f3,f2,f1,f0,%2,0\n add.s f4,f0,f3", 32)
MEASURE(m266, "", "ee.ldf.128.ip f3,f2,f1,f0,%2,0\n _nop\n add.s f4,f0,f3", 32)
MEASURE(m267, "", "ee.vst.128.ip q0,%2,0\n memw", 32)
MEASURE(m268, "", "ee.vst.128.ip q0,%2,0\n l32i a8,%2,0", 32)

static const Row rows[] = {
  {"empty", m0, 1},
  {"nop", m1, 32},
  {"zero.q", m2, 32},
  {"vld.128.ip", m3, 32},
  {"vst.128.ip", m4, 32},
  {"vld.l.64.ip", m5, 32},
  {"vst.l.64.ip", m6, 32},
  {"vldbc.16.ip", m7, 32},
  {"vldbc.32", m8, 32},
  {"vldhbc.16.incp", m9, 32},
  {"ldf.128.ip", m10, 32},
  {"ldf.64.ip", m11, 32},
  {"stf.128.ip", m12, 32},
  {"vadds.s16", m13, 32},
  {"vadds.s16 chained", m14, 32},
  {"vmul.s16", m15, 32},
  {"vmul.s16 chained", m16, 32},
  {"vmulas.s16.accx", m17, 32},
  {"vmulas.s8.accx", m18, 32},
  {"vmulas.s16.qacc", m19, 32},
  {"vsmulas.s16.qacc", m20, 32},
  {"cmul.s16", m21, 32},
  {"cmul.s16 chained", m22, 32},
  {"vrelu.s16", m23, 32},
  {"vprelu.s16", m24, 32},
  {"vcmp.gt.s16", m25, 32},
  {"vmax.s16 chained", m26, 32},
  {"orq chained", m27, 32},
  {"vsr.32 chained", m28, 32},
  {"src.q", m29, 32},
  {"src.q.qup", m30, 32},
  {"vzip.16", m31, 32},
  {"vunzip.16", m32, 32},
  {"movi.32.a", m33, 32},
  {"movi.32.q", m34, 32},
  {"srs.accx", m35, 32},
  {"srcmb.s16.qacc", m36, 32},
  {"zero.accx", m37, 32},
  {"zero.qacc", m38, 32},
  {"mov.s16.qacc", m39, 32},
  {"ldqa.s16.128.ip", m40, 32},
  {"ld.accx.ip", m41, 32},
  {"st.accx.ip", m42, 32},
  {"ld.qacc_h.l.128.ip", m43, 32},
  {"st.qacc_h.l.128.ip", m44, 32},
  {"fft.r2bf.s16", m45, 32},
  {"fft.cmul.s16.ld.xp", m46, 32},
  {"bitrev", m47, 32},
  {"clr_bit_gpio_out", m48, 32},
  {"get_gpio_in", m49, 32},
  {"wur.sar_byte", m50, 32},
  {"rur.accx_0", m51, 32},
  {"wsr.sar", m52, 32},
  {"vmulas.s16.accx.ld.ip", m53, 32},
  {"vmulas.s16.accx.ld.ip.qup", m54, 32},
  {"vadds.s16.ld.incp", m55, 32},
  {"vadds.s16.st.incp", m56, 32},
  {"vld, vadds, 0 between", m57, 32},
  {"vld, vadds, 1 between", m58, 32},
  {"vld, vadds, 2 between", m59, 32},
  {"vld, vmul, 0 between", m60, 32},
  {"vld, vmul, 1 between", m61, 32},
  {"vld, vmul, 2 between", m62, 32},
  {"vld, vmulas.accx, 0 between", m63, 32},
  {"vld, vmulas.accx, 1 between", m64, 32},
  {"vld, vmulas.accx, 2 between", m65, 32},
  {"vld, vst its value, 0 between", m66, 32},
  {"vld, vst its value, 1 between", m67, 32},
  {"vld, vst its value, 2 between", m68, 32},
  {"vld, orq, 0 between", m69, 32},
  {"vld, orq, 1 between", m70, 32},
  {"vld, orq, 2 between", m71, 32},
  {"vld, movi.32.a, 0 between", m72, 32},
  {"vld, movi.32.a, 1 between", m73, 32},
  {"vld, movi.32.a, 2 between", m74, 32},
  {"vld, src.q, 0 between", m75, 32},
  {"vld, src.q, 1 between", m76, 32},
  {"vld, src.q, 2 between", m77, 32},
  {"vld, vzip, 0 between", m78, 32},
  {"vld, vzip, 1 between", m79, 32},
  {"vld, vzip, 2 between", m80, 32},
  {"vldbc, vmul, 0 between", m81, 32},
  {"vldbc, vmul, 1 between", m82, 32},
  {"vldbc, vmul, 2 between", m83, 32},
  {"vadds, vmul, 0 between", m84, 32},
  {"vadds, vmul, 1 between", m85, 32},
  {"vadds, vmul, 2 between", m86, 32},
  {"vadds, vst its value, 0 between", m87, 32},
  {"vadds, vst its value, 1 between", m88, 32},
  {"vadds, vst its value, 2 between", m89, 32},
  {"vadds, movi.32.a, 0 between", m90, 32},
  {"vadds, movi.32.a, 1 between", m91, 32},
  {"vadds, movi.32.a, 2 between", m92, 32},
  {"vmul, vadds, 0 between", m93, 32},
  {"vmul, vadds, 1 between", m94, 32},
  {"vmul, vadds, 2 between", m95, 32},
  {"vmul, vmul, 0 between", m96, 32},
  {"vmul, vmul, 1 between", m97, 32},
  {"vmul, vmul, 2 between", m98, 32},
  {"vmul, vst its value, 0 between", m99, 32},
  {"vmul, vst its value, 1 between", m100, 32},
  {"vmul, vst its value, 2 between", m101, 32},
  {"vmul, movi.32.a, 0 between", m102, 32},
  {"vmul, movi.32.a, 1 between", m103, 32},
  {"vmul, movi.32.a, 2 between", m104, 32},
  {"vcmp, andq, 0 between", m105, 32},
  {"vcmp, andq, 1 between", m106, 32},
  {"vcmp, andq, 2 between", m107, 32},
  {"cmul, vadds, 0 between", m108, 32},
  {"cmul, vadds, 1 between", m109, 32},
  {"cmul, vadds, 2 between", m110, 32},
  {"fft.r2bf, vadds, 0 between", m111, 32},
  {"fft.r2bf, vadds, 1 between", m112, 32},
  {"fft.r2bf, vadds, 2 between", m113, 32},
  {"srcmb, vadds, 0 between", m114, 32},
  {"srcmb, vadds, 1 between", m115, 32},
  {"srcmb, vadds, 2 between", m116, 32},
  {"vmulas.accx, srs.accx, 0 between", m117, 32},
  {"vmulas.accx, srs.accx, 1 between", m118, 32},
  {"vmulas.accx, srs.accx, 2 between", m119, 32},
  {"vmulas.accx, srs.accx, 3 between", m120, 32},
  {"vmulas.qacc, srcmb, 0 between", m121, 32},
  {"vmulas.qacc, srcmb, 1 between", m122, 32},
  {"vmulas.qacc, srcmb, 2 between", m123, 32},
  {"vmulas.qacc, srcmb, 3 between", m124, 32},
  {"vmulas.accx, rur.accx_0, 0 between", m125, 32},
  {"vmulas.accx, rur.accx_0, 1 between", m126, 32},
  {"vmulas.accx, rur.accx_0, 2 between", m127, 32},
  {"vmulas.accx, rur.accx_0, 3 between", m128, 32},
  {"vmulas.accx, st.accx, 0 between", m129, 32},
  {"vmulas.accx, st.accx, 1 between", m130, 32},
  {"vmulas.accx, st.accx, 2 between", m131, 32},
  {"vmulas.qacc, st.qacc_h, 0 between", m132, 32},
  {"vmulas.qacc, st.qacc_h, 1 between", m133, 32},
  {"vmulas.qacc, st.qacc_h, 2 between", m134, 32},
  {"zero.accx, vmulas.accx, 0 between", m135, 32},
  {"zero.accx, vmulas.accx, 1 between", m136, 32},
  {"zero.accx, vmulas.accx, 2 between", m137, 32},
  {"ld.accx, vmulas.accx, 0 between", m138, 32},
  {"ld.accx, vmulas.accx, 1 between", m139, 32},
  {"ld.accx, vmulas.accx, 2 between", m140, 32},
  {"srs.accx, add, 0 between", m141, 32},
  {"srs.accx, add, 1 between", m142, 32},
  {"srs.accx, add, 2 between", m143, 32},
  {"movi.32.a, add, 0 between", m144, 32},
  {"movi.32.a, add, 1 between", m145, 32},
  {"movi.32.a, add, 2 between", m146, 32},
  {"movi.32.q, vadds, 0 between", m147, 32},
  {"movi.32.q, vadds, 1 between", m148, 32},
  {"movi.32.q, vadds, 2 between", m149, 32},
  {"vld its address, l32i, 0 between", m150, 32},
  {"vld its address, l32i, 1 between", m151, 32},
  {"vld its address, l32i, 2 between", m152, 32},
  {"l32i, vld at it, 0 between", m153, 32},
  {"l32i, vld at it, 1 between", m154, 32},
  {"l32i, vld at it, 2 between", m155, 32},
  {"l32i, movi.32.q, 0 between", m156, 32},
  {"l32i, movi.32.q, 1 between", m157, 32},
  {"l32i, movi.32.q, 2 between", m158, 32},
  {"add, vld at it, 0 between", m159, 32},
  {"add, vld at it, 1 between", m160, 32},
  {"add, vld at it, 2 between", m161, 32},
  {"wsr.sar, vmul, 0 between", m162, 32},
  {"wsr.sar, vmul, 1 between", m163, 32},
  {"wsr.sar, vmul, 2 between", m164, 32},
  {"wsr.sar, vsr.32, 0 between", m165, 32},
  {"wsr.sar, vsr.32, 1 between", m166, 32},
  {"wsr.sar, vsr.32, 2 between", m167, 32},
  {"wur.sar_byte, src.q, 0 between", m168, 32},
  {"wur.sar_byte, src.q, 1 between", m169, 32},
  {"wur.sar_byte, src.q, 2 between", m170, 32},
  {"vmulas.ld, use of the load, 0 between", m171, 32},
  {"vmulas.ld, use of the load, 1 between", m172, 32},
  {"vmulas.ld, use of the load, 2 between", m173, 32},
  {"vadds.ld, use of the sum, 0 between", m174, 32},
  {"vadds.ld, use of the sum, 1 between", m175, 32},
  {"vadds.ld, use of the sum, 2 between", m176, 32},
  {"ldf, add.s, 0 between", m177, 32},
  {"ldf, add.s, 1 between", m178, 32},
  {"ldf, add.s, 2 between", m179, 32},
  {"add.s, stf, 0 between", m180, 32},
  {"add.s, stf, 1 between", m181, 32},
  {"add.s, stf, 2 between", m182, 32},
  {"add.s, stf, 3 between", m183, 32},
  {"bitrev, use, 0 between", m184, 32},
  {"bitrev, use, 1 between", m185, 32},
  {"bitrev, use, 2 between", m186, 32},
  {"vadds of others, srcmb, 0 between", m187, 32},
  {"vadds of others, srcmb, 1 between", m188, 32},
  {"vadds of its register, srcmb, 0 between", m189, 32},
  {"vadds of its register, srcmb, 1 between", m190, 32},
  {"vadds to its register, srcmb, 0 between", m191, 32},
  {"vadds to its register, srcmb, 1 between", m192, 32},
  {"orq of its register, srcmb, 0 between", m193, 32},
  {"orq of its register, srcmb, 1 between", m194, 32},
  {"vst of its register, srcmb, 0 between", m195, 32},
  {"vst of its register, srcmb, 1 between", m196, 32},
  {"mov.s16.qacc, srcmb, 0 between", m197, 32},
  {"mov.s16.qacc, srcmb, 1 between", m198, 32},
  {"zero.qacc, srcmb, 0 between", m199, 32},
  {"zero.qacc, srcmb, 1 between", m200, 32},
  {"ldqa, srcmb, 0 between", m201, 32},
  {"ldqa, srcmb, 1 between", m202, 32},
  {"vsmulas.qacc, srcmb, 0 between", m203, 32},
  {"vsmulas.qacc, srcmb, 1 between", m204, 32},
  {"ld.qacc_h.l, srcmb, 0 between", m205, 32},
  {"ld.qacc_h.l, srcmb, 1 between", m206, 32},
  {"srcmb, vst its value, 0 between", m207, 32},
  {"srcmb, vst its value, 1 between", m208, 32},
  {"srcmb, orq of others, 0 between", m209, 32},
  {"srcmb, orq of others, 1 between", m210, 32},
  {"srs.accx, vmulas.accx, 0 between", m211, 32},
  {"srs.accx, vmulas.accx, 1 between", m212, 32},
  {"ldqa, vmulas.qacc, 0 between", m213, 32},
  {"ldqa, vmulas.qacc, 1 between", m214, 32},
  {"ld.qacc_h.l, vmulas.qacc, 0 between", m215, 32},
  {"ld.qacc_h.l, vmulas.qacc, 1 between", m216, 32},
  {"ld.qacc_h.h, vmulas.qacc, 0 between", m217, 32},
  {"ld.qacc_h.h, vmulas.qacc, 1 between", m218, 32},
  {"mov.s16.qacc, vmulas.qacc, 0 between", m219, 32},
  {"mov.s16.qacc, vmulas.qacc, 1 between", m220, 32},
  {"vld its factor q2, vmulas.qacc, 0 between", m221, 32},
  {"vld its factor q2, vmulas.qacc, 1 between", m222, 32},
  {"ld.accx, srs.accx, 0 between", m223, 32},
  {"ld.accx, srs.accx, 1 between", m224, 32},
  {"fft.cmul.ld, vadds, 0 between", m225, 32},
  {"fft.cmul.ld, vadds, 1 between", m226, 32},
  {"fft.ams.ld.incp, vadds, 0 between", m227, 32},
  {"fft.ams.ld.incp, vadds, 1 between", m228, 32},
  {"vprelu, vadds, 0 between", m229, 32},
  {"vprelu, vadds, 1 between", m230, 32},
  {"vrelu, vadds, 0 between", m231, 32},
  {"vrelu, vadds, 1 between", m232, 32},
  {"vmul.ld its product, vadds, 0 between", m233, 32},
  {"vmul.ld its product, vadds, 1 between", m234, 32},
  {"vmul.ld its load, vadds, 0 between", m235, 32},
  {"vmul.ld its load, vadds, 1 between", m236, 32},
  {"src.q.ld its load, vadds, 0 between", m237, 32},
  {"src.q.ld its load, vadds, 1 between", m238, 32},
  {"ldxq.32, vadds, 0 between", m239, 32},
  {"ldxq.32, vadds, 1 between", m240, 32},
  {"vld.h.64, vadds, 0 between", m241, 32},
  {"vld.h.64, vadds, 1 between", m242, 32},
  {"movi.32.q, vadds, 0 between", m243, 32},
  {"movi.32.q, vadds, 1 between", m244, 32},
  {"mv.qr, vadds, 0 between", m245, 32},
  {"mv.qr, vadds, 1 between", m246, 32},
  {"vsl.32, vadds, 0 between", m247, 32},
  {"vsl.32, vadds, 1 between", m248, 32},
  {"slci.2q, vadds, 0 between", m249, 32},
  {"slci.2q, vadds, 1 between", m250, 32},
  {"vzip, vadds, 0 between", m251, 32},
  {"vzip, vadds, 1 between", m252, 32},
  {"fft.ams.ld.incp, its second, 0 between", m253, 32},
  {"fft.ams.ld.incp, its second, 1 between", m254, 32},
  {"ld.ua_state, fft.r2bf, 0 between", m255, 32},
  {"ld.ua_state, fft.r2bf, 1 between", m256, 32},
  {"get_gpio_in, add, 0 between", m257, 32},
  {"get_gpio_in, add, 1 between", m258, 32},
  {"rur.accx_0, add, 0 between", m259, 32},
  {"rur.accx_0, add, 1 between", m260, 32},
  {"vmul, vmax to its product, 0 between", m261, 32},
  {"vmul, vmax to its product, 1 between", m262, 32},
  {"l32i, srs.accx by it, 0 between", m263, 32},
  {"l32i, srs.accx by it, 1 between", m264, 32},
  {"ldf.128, add.s of its last, 0 between", m265, 32},
  {"ldf.128, add.s of its last, 1 between", m266, 32},
  {"vst, memw", m267, 32},
  {"vst, l32i", m268, 32},
};
