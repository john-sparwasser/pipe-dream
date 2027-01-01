; Level record stepping shared by vanilla variants and custom sprites.
pushpc
; $02A846 steps Y from one record's second byte to the next record: 3 bytes in SMW, so a record
; with extra bytes would be read from its middle. Step by the size table's length instead. The loader
; passes every record up to the camera's here, so with no long record the quicker step stays.
if !LongRecords
org $02A846
    JML StepRecord
endif
; A record that spawned does not pass there: the sprite spawn and the shooter spawn each step 3
; bytes themselves and end `INX : JMP $A82E`. Lunar Magic's goal tape work, which takes the place of
; the sprite spawn's INY : LDX $02, comes back to that INX. On SA-1 the pack's own JML is at both.
org $02A9DA
    JML SpriteSpawned
org $02ABEE
    JML ShooterSpawned
pullpc

; 16-bit X and Y for a table lookup, and back as they were: on LoROM the loader's are 8-bit, on SA-1 they
; may already be 16-bit, and a SEP #$10 there would cut Y's high byte.
macro index16()
    if !SA1
        PHP
    endif
    REP #$10
endmacro
macro index_back()
    if !SA1
        PLP
    else
        SEP #$10
    endif
endmacro

; After a spawn: X = the record's index ($02), Y = the record's start + 3. Back to its second byte and
; on as from any other record, which also lets Lunar Magic's step rebase $CE. On SA-1 X and Y are
; 16-bit: the sprite spawn still has the Y the pack pushed at $02A8E1 on the stack, and X's high byte
; is whatever $03 held.
SpriteSpawned:
if !SA1
    PLA
    PLA
endif
ShooterSpawned:
if !SA1
    PHY
    SEP #$10
    REP #$10
    PLY
endif
    DEY
    DEY
; Y at the record's second byte; X counts records. 8-bit A/X/Y — but 16-bit X and Y on SA-1, where
; the pack runs the loader so (boost/sprite_load.asm), and Y then goes past 255.
StepRecord:
if !LmStep != 0 && !LongPlainRecords == 0
    DEY                         ; most records have no extra bits, and Lunar Magic's own step is right for them
    LDA [$CE],y
    INY
    AND #$0C
    BNE +
    JML !LmStep
+
endif
    PHX
    DEY
    LDA [$CE],y                 ; extra bits → the table's high byte
    AND #$0C
    LSR
    LSR
    XBA
    INY
    INY
    LDA [$CE],y                 ; the number → its low byte
    DEY
    %index16()
    TAX
    LDA.l !SizeTable,x
    %index_back()
    PLX
    CMP #$03
    BCS +
    LDA #$03
+   DEC                         ; Y was one byte in: it moves on by length - 1
if !SA1
    REP #$21                    ; all 16 bits of Y
    AND #$00FF
    PHY
    ADC $01,s
    TAY
    PLA
    SEP #$20
else
    CLC
    PHY
    ADC $01,s
    TAY
    PLA
endif
    INX
if !LmStep != 0
if !SA1
    DEY                         ; Lunar Magic's step goes on with BPL on Y: Y's own sign, all 16 bits
    INY
else
    TYA                         ; Lunar Magic's step goes on with BPL on Y, rebasing $CE
endif
    JML !LmStep+3               ; past its own INX : INY : INY
else
    JML $02A82E
endif
