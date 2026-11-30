ENTRY(_start)
MEMORY { ram (rwx) : ORIGIN = 0x40000000, LENGTH = 4M }
SECTIONS
{
    .vectors 0x40000000 : { KEEP(*(.vectors)) } > ram
    .text : { *(.literal .text .literal.* .text.*) } > ram
    .rodata : { *(.rodata .rodata.*) } > ram
    .data : { *(.data .data.*) } > ram
    .bss (NOLOAD) : { _bss_start = .; *(.bss .bss.* COMMON) _bss_end = .; } > ram
    _stack_top = ORIGIN(ram) + LENGTH(ram) - 16;
}
