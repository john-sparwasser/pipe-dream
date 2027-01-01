; Adapted from SpritePropertiesExtraBit.asm. SpriteProperties.cs maps the low
; extra bit to the two choices. Enable the optional $8C choice too.
if !SA1 == 0
    lorom
endif
freecode
if !CustomSprites == 0
    incsrc "records.asm"
    incsrc "bits.asm"
endif

ReadBit:
    LDA !extra_bits,x
    AND #$04
    RTL

; Preserve the original value for routines that store the result of AND #$10.
ReadPositionBit:
    LDA !extra_bits,x
    AND #$04
    ASL #2
    RTL

; Memory 01 reserves high slots for long ropes. The slot is not known yet,
; so read the record itself. SA-1 saves its 16-bit record offset on the stack.
RopeBit:
    PHY
if !SA1
    REP #$30
    LDA $05,s                   ; past the JSL return and the 8-bit memory index
    TAY
    SEP #$20
    LDA [$CE],y
    SEP #$10
else
    LDY $03
    LDA [$CE],y
endif
    PLY
    AND #$04
    RTL

; $E0 creates three $A3s outside the normal loader. Y still addresses
; the first record byte here. Never pass its position bits to the children.
GroupBit:
    LDA [$CE],y
    AND #$04
    STA $0A
    LDA #$02
    STA $04
    RTL

ChildBit:
    LDA $0A
    STA !extra_bits,x
    LDA $00
    STA !E4,x
    RTL

; Both vanilla routines shift X right four times and mask to two bits.
; Keep their AND #$03 and the original tables, including small-player power-ups.
ReadVariant:
    LDA !extra_byte_1,x
    RTL

org $0183A4                     ; 4C exploding block, 9D bubble, BC statue
    JSL ReadVariant
    NOP #2
org $01AD59                     ; 83, 84 flying question blocks
    JSL ReadVariant
    NOP #2

org $01856E                     ; 09 bouncing Koopa
    autoclean JSL ReadPositionBit
org $0184CE                     ; 1E, 4D, 4E, AD, B1, C1
    JSL ReadPositionBit
org $01B950                     ; 22-25 net Koopas
    LDY #$00
    JSL ReadBit
org $01841B                     ; 3A-3C, A5, A6
    LDY #$00
    JSL ReadPositionBit

; Spike Top used to call the middle of the six bytes above. Keep its
; player-relative direction (Y=0 -> $10, Y=1 -> 0) and enter after them.
org $0183F5
    TYA
    LDY #$00
    DEC
    AND #$10
    NOP
    JSR $8421
    assert pc() == $0183FF

org $01844E                     ; 3E switch, two shifts remain
    JSL ReadBit
org $01D6D2                     ; 63 platform width
    JSL ReadPositionBit
    NOP #2
org $02A909                     ; 64 reserved slots
    JSL RopeBit
org $01D6C4                     ; 64 rope clipping
    JSL ReadBit
    BEQ RopeReady
    NOP #3
org $01D6E0
RopeReady:
org $01DC71                     ; 64 rope graphics and OAM count
    JSL ReadBit
    BNE LongRope
    LDA #$05
    BRA DrawRope
org $01DC7C
LongRope:
org $01DC7E
DrawRope:
org $01DCC1
    JSL ReadBit
    BNE LongCount
    LDA #$04
    BRA SetCount
org $01DCCC
LongCount:
org $01DCCE
SetCount:
org $01D6F0                     ; 65-68 line-guided enemies
    JSL ReadBit
org $018531                     ; 73 Super Koopa
    JSL ReadBit
org $02F4DA                     ; 8C side exit with or without smoke
    JSL ReadBit
org $0183C0                     ; 8F scale platforms
    JSL ReadPositionBit
org $02C3A1                     ; 94 Chuck, three shifts remain, tests carry
    JSL ReadBit
org $02D631                     ; 9E, A3 rotation
    LDY #$02
    JSL ReadBit
org $02AF41                     ; E0 group
    JSL GroupBit
org $02AF59
    JSL ChildBit
org $01B21C                     ; A4 floating spike ball
    JSL ReadBit
org $038D87                     ; B9 message box
    JSL ReadBit
org $018328                     ; BA timed lift
    JSL ReadBit
