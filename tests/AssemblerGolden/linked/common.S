; SPDX-License-Identifier: MIT
; Copyright (c) 2026 Brian Fiegel.
; The order of .comm variables, which is avr-ld's: each address is in the words of a table.
#include <avr/io.h>

 .comm alpha,4
 .comm beta,1
 .comm gamma,2
 .comm delta,8
 .comm count,1
 .comm sum,2
 .comm x,1
 .comm y,1
 .comm z,1
 .comm buffer,16
 .comm value1,1
 .comm value2,1
 .comm total,4
 .global main
main: ret
 .word alpha,beta,gamma,delta,count,sum,x,y,z,buffer,value1,value2,total
