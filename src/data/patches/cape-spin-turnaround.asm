; Cape spin turnaround
; Turn Mario around once per cape spin started in flight, even with repeated X/Y presses. Keeps horizontal momentum.
;
; Adapted from Beta Logic's Capespin-in-Flight fix.
; Reserve one free RAM byte. Bit 7 means a turn is pending, bit 0 is the target.
if read1($00FFD5) == $23
    sa1rom
    !addr = $6000
else
    lorom
    !addr = $0000
endif
!turn = $140B|!addr
!spin = $14A6|!addr
!flight = $1407|!addr
!spinJump = $140D|!addr

; The start hook returns past both the timer write and the spin sound.
assert read3($00D076) == $8D12A9 && read2($00D079) == !spin, "Incompatible cape spin timer hook"
assert read3($00D07B) == $8D04A9 && read2($00D07E) == ($1DFC|!addr), "Incompatible cape spin sound"
assert read4($00CF3D) == $19A47685, "Incompatible spin animation hook"

org $00D076
    autoclean jsl StartSpin
    rts

org $00CF3D
    autoclean jsl SpinDirection

freecode
StartSpin:
    lda !spin
    beq .start
    lda !turn
    bmi .return             ; A repeat cannot restart a pending turn, even on tick 1.
.start
    stz !turn
    lda !flight
    beq .vanilla
    lda $76
    eor #$01
    ora #$80
    sta !turn
.vanilla
    lda #$12
    sta !spin
    lda #$04
    sta $1DFC|!addr
.return
    rtl

; A holds the original animation direction. Keep it until the last spin tick.
SpinDirection:
    ldy !turn
    bpl .store
    ldy $72                 ; Releasing run can end flight while still airborne.
    beq .cancel
    ldy !spinJump           ; Getting hit in flight forces a spin jump.
    bne .cancel
    ldy $19
    cpy #$02
    bne .cancel
    ldy !spin
    cpy #$01
    bne .store
    lda !turn
    and #$01
    stz !spin
.cancel
    stz !turn
.store
    sta $76
    ldy $19
    rtl
