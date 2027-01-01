; Common to vanilla sprite properties and the full custom sprite driver.
pushpc
; The spawn stores the record's first byte AND #$0D into a position's high byte: bit 0 is the
; position, bits 2-3 are the extra bits, which belong in a table of their own. $02A94B is the
; vertical-level store (into $14E0), $02A963 the one Lunar Magic's horizontal path calls (into
; $14D4, and the caller then ANDs A with #$01, so A must still hold bit 0).
org $02A94B
    JSL KeepBitsX
    NOP
org $02A963
    JSL KeepBitsY
    NOP
; The spawn's JSL to the table setup: for a custom sprite, its own tables after SMW's.
org $02A9C9
    JSL Spawn
; The end of $07F722, which every spawn runs through to clear a slot: clear the custom state too,
; so a slot a custom sprite left is a vanilla one again.
org $07F785
    JML ClearSlot
pullpc

KeepBitsX:
    PHA
    JSR KeepExtraBits
    PLA
    AND #$01
    STA !14E0,x
    RTL

KeepBitsY:
    PHA
    JSR KeepExtraBits
if read1($01C08C) == $9D        ; SMW's goal tape INIT takes its exit from this byte (STA $187B,x), then
    LDA $05                     ; clears the bits out of it. Lunar Magic NOPs that and passes them itself.
    CMP #$7B
    BNE +
    PLA
    AND #$0D
    STA !14D4,x
    RTL
+
endif
    PLA
    AND #$01
    STA !14D4,x
    RTL

; A = a record's first byte, $05 = its number. 7B is always SMW's goal tape, whatever the project has
; in that slot: its extra bits choose the exit, so none of them makes it custom.
KeepExtraBits:
    AND #$0C
    STA !extra_bits,x
    LDA $05
    CMP #$7B
    BNE +
    LDA !extra_bits,x
    AND #$04
    STA !extra_bits,x
+   RTS

; Y at the record's number. SMW's setup clears the slot (and with it the bits KeepBits put there),
; so they are kept across it. The setup is whatever the hook displaced (!SpawnSetup): SMW's $07F7D2,
; or on SA-1 the pack's wrapper of it for the loader's 16-bit index registers.
Spawn:
    LDA !extra_bits,x
    PHA
    JSL !SpawnSetup
    PLA
    STA !extra_bits,x
    AND #$08
    BEQ .vanilla
if !CustomSprites
    LDA [$CE],y
    STA !new_sprite_num,x
    JSR ExtraBytes
    JSL SetTables
endif
    RTL
.vanilla
if !Variants
    ; Y points at the sprite number. Preserve it for the next record.
    LDA [$CE],y
    CMP #$4C
    BEQ .read
    CMP #$83
    BEQ .read
    CMP #$84
    BEQ .read
    CMP #$9D
    BEQ .read
    CMP #$BC
    BNE .done
.read
    INY
    LDA [$CE],y
    DEY
    STA !extra_byte_1,x
.done
endif
    RTL

ClearSlot:
    LDA #$00
    STA !extra_bits,x
if !Variants
    STA !extra_byte_1,x
endif
    LDA #$01
    STA !15A0,x
    RTL
