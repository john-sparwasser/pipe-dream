; Spawn cluster sprite A at $04-$05 (X), $06-$07 (Y), offset by $00, $01 (signed), in the first
; free cluster slot from 19 down, and set $18B8, without which SMW runs no cluster sprite: C clear
; and Y = the slot, or C set and Y = $FF. 8-bit A/X/Y; X and $00-$07 kept. DB on low RAM.
; Pipe Dream's, MIT, written from reference/PIXI_ROUTINES.md.
    XBA                         ; the number waits in B
    LDY #$13
-   LDA $1892|!addr,y
    BEQ .found
    DEY
    BPL -
    SEC
    RTL
.found
    XBA
    STA $1892|!addr,y
    LDA #$01
    STA $18B8|!addr
    LDA $04
    CLC
    ADC $00
    STA $1E16|!addr,y
    LDA $00
    AND #$80
    BEQ +
    LDA #$FF
+   ADC $05
    STA $1E3E|!addr,y
    LDA $06
    CLC
    ADC $01
    STA $1E02|!addr,y
    LDA $01
    AND #$80
    BEQ +
    LDA #$FF
+   ADC $07
    STA $1E2A|!addr,y
    CLC
    RTL
