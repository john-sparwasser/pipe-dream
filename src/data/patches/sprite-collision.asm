; Sprite collision optimization
; Skip distant sprite pairs early. Also optimize sprite movement, terrain checks and Mario's hitbox tests.
;
; US SMW. Native mode, binary arithmetic, 8-bit indexes.
; Keep all level-height checks, screen pointer operands, Map16 calls,
; block return addresses and out-of-bounds handlers at their original PCs.
!sa1 = 0
if read1($00FFD5) == $23
    sa1rom
    !sa1 = 1
else
    lorom
    assert read1($00FFD5) == $20 || read1($00FFD5) == $30, "Expected LoROM or SA-1 Pack"
endif

if !sa1
    !status = $3242
    !tweaker = $762C
    !timer = $3308
    !tongue = $754C
    !net = $75A4
    !xLow = $322C
    !xHigh = $326E
    !partner = $7695
    !clip = $75EA
    !water = $75BA
    !speedX = $B6
    !speedY = $9E
else
    !status = $14C8
    !tweaker = $1686
    !timer = $1564
    !tongue = $15D0
    !net = $1632
    !xLow = $00E4
    !xHigh = $14E0
    !partner = $1695
    !clip = $1662
    !water = $164A
    !speedX = $B6
    !speedY = $AA
endif

; Check the original spans before replacing them. The fingerprints are
; base-31 sums modulo 2^31 over [start, end). Skip variable LM operands.
macro check(start, end, standard, pack)
    !sum = 0
    !pos #= <start>
    while !pos < <end>
        !sum #= (((!sum*31)+read1(!pos))&$7FFFFFFF)
        !pos #= !pos+1
    endwhile
    if !sa1
        assert !sum == <pack>, "Unexpected SA-1 Pack code at <start>"
    else
        assert !sum == <standard>, "Unexpected SMW code at <start>"
    endif
endmacro

%check($00F461, $00F478, $7811E46F, $2A59BCCF)
%check($01902E, $019085, $0022DCB9, $59DAD777)
%check($019466, $01948D, $4D1B27E4, $37D61CE7)
%check($01949A, $01949F, $01802DB3, $01802DB3)
%check($0194AC, $0194B4, $25137915, $25137915)
%check($0194DB, $0194E3, $19A17A6D, $150FDB9A)
%check($01A417, $01A4B0, $79F07CAB, $496378D1)
%check($03B72B, $03B75C, $44293A44, $44293A44)
; FastROM can change any of the four bank bytes to $80.
assert (read4($01948D)&$7FFFFFFF) == $00BA80BF
assert (read4($019496)&$7FFFFFFF) == $00BA8EBF
assert (read4($01949F)&$7FFFFFFF) == $00BABCBF
assert (read4($0194A8)&$7FFFFFFF) == $00BACABF
!pos = $00BA80
while !pos < $00BA9C
    assert read4(!pos) == 0, "Expected zero vertical screen low bytes"
    !pos #= !pos+4
endwhile
if !sa1
    assert read1($01A413) == $5C && read1($01A4B0) == $5C, "Expected SA-1 Pack loop hooks"
else
    assert read3($01A4B3) == $A4174C, "Unexpected sprite pair loop"
endif

; Mario enters with 16-bit A = $98. Test the mode in X so the
; horizontal path can reuse A. Leave JSR $F465 and its return intact.
org $00F46B
MarioPoint:
    ldx $8E
    beq .horizontal
    txa
    bpl .vertical
    jmp $F4EC
assert pc() <= $00F476
org $00F476
.horizontal
    rep #$20
assert pc() == $00F478
org $00F4A6
.vertical

; Normalize all nonzero water states to index 1. This frees one byte
; for the dry path without moving JSR $9140 or changing its stack.
org $019035
WaterIndex:
    ldy !water,x
    beq .dry
    ldy #$01
    lda !speedY,x
    bpl .dry
    cmp #$E8
    bcs .dry
    lda #$E8
    sta !speedY,x
.dry
    lda !speedY,x
    clc
    adc $9030,y
GravityCap:
    bmi .store
    cmp $902E,y
    bcc .store
    lda $902E,y
.store
    sta !speedY,x
    ldy !water,x
    beq .dry
    lda !speedX,x
    pha
    ; Signed half plus signed quarter. Preserve the quarter in $00.
    cmp #$80
    ror
    sta !speedX,x
    cmp #$80
    ror
    sta $00
    clc
    adc !speedX,x
    sta !speedX,x
    jsr $ABCC
    pla
    sta !speedX,x
    bra .objects
.dry
    jsr $ABCC
.objects
assert pc() == $01907C

; A successful Y check leaves C clear. Absolute indexed LDA takes the
; same cycles as direct indexed LDA here and fills the removed CLC.
if !sa1 == 0
org $01946C
    lda.w $00E4,x
assert pc() == $01946F
org $0194DD
    lda.w $00E4,x
assert pc() == $0194E0
endif

; All vertical screen low bytes are zero. Skip their loads and keep
; the packed tile index. Leave the four long operands at their original
; addresses so a later FastROM conversion can still update their banks.
org $01948B
VerticalIndex:
    bra .low
assert pc() == $01948D
org $01949A
.low
    sta $05
    ldx $0D
    clc
assert pc() == $01949F

macro candidateX()
if !sa1
    lda ($EE)
else
    lda $E4,x
endif
endmacro

; Sprite pairs. Keep vanilla's slot order, parity gate and combined
; exclusion test. Move the loop back edge within branch range.
org $01A417
PairLoop:
    lda !status,x
    cmp #$08
    bcc .next
    ; CMP left carry set. The low byte of (dx + 16) must be < 32.
    ; This can reject a pair, but cannot establish contact across screens.
    %candidateX()
    sbc.w !xLow,y
    clc
    adc #$10
    cmp #$20
    bcs .next
    lda !tweaker,x
    ora !tweaker,y
    and #$08
    ora !timer,x
    ora !timer,y
    ora !tongue,x
    ora !net,x
    eor !net,y
    beq .distance
.next
if !sa1
    ; The pack must update its indirect slot pointers for every candidate.
    jmp $A4B0
else
    dex
    bpl PairLoop
    bra .done
endif
    ; Both branches above skip the space before the full X check.
assert pc() <= $01A44A
org $01A44A
.distance
    ; For the surviving low bytes ($F0..$FF or $00..$0F), bit 7
    ; is the carry from adding 16. Propagate it to the high difference.
    %candidateX()
    sec
    sbc.w !xLow,y
    sta $00
    lda !xHigh,x
    sbc !xHigh,y
    asl $00
    adc #$00
    cmp #$01
    bcs .next
    stx !partner
    ldy #$00
    lda !clip,x
    and #$0F
    beq .short
    iny
.short
if !sa1
    lda ($CC)
else
    lda $D8,x
endif
    ; Carry is still clear from the horizontal range test.
assert pc() == $01A46F
; Leave the vertical coordinate calculation intact.
if !sa1 == 0
org $01A4AB
    bcs .next
org $01A4B6
.done
endif

; Shared hitbox test, including Mario vs sprite. Only the carry from
; low difference + $80 reaches the high-byte addition.
org $03B72E
ContactAxis:
org $03B73B
    asl
    lda $0C
    adc #$00
    bne .done
    lda $04,x
    sec
    sbc $00,x
    clc
    adc $06,x
    sta $0F
    lda $02,x
    clc
    adc $06,x
    cmp $0F
    bcc .done
    dex
    bpl ContactAxis
.done
    plx
    rtl
assert pc() <= $03B75C
