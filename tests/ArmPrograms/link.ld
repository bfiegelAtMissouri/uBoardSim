ENTRY(reset_handler)
MEMORY { ram (rwx) : ORIGIN = 0x20000000, LENGTH = 256K }
SECTIONS
{
    .vectors 0x20000000 : { KEEP(*(.vectors)) } > ram
    .text : { *(.text .text.*) } > ram
    .rodata : { *(.rodata .rodata.*) } > ram
    .data : { *(.data .data.*) } > ram
    .bss (NOLOAD) : { . = ALIGN(4); _bss_start = .; *(.bss .bss.* COMMON) . = ALIGN(4); _bss_end = .; } > ram
    _stack_top = ORIGIN(ram) + LENGTH(ram);
    _process_stack_top = _stack_top - 0x1000;
    /DISCARD/ : { *(.ARM.exidx .ARM.exidx.* .ARM.attributes .comment) }
}
