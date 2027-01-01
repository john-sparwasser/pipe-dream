; Sprite dispatch optimization
; Find the code of Rexes, Mega Moles and 34 other sprites with a table instead of up to 36 comparisons per sprite per frame.
;
; US SMW. The sprites are the ones in bank 3: $1B, $51, $7A, $7C and $A0-$C8.
; Every number still reaches the routine it did, with the same X, data bank and stack.
; A Rex is found in a third of the cycles. The few that SMW compares first ($1B, $51, $C6-$C8) take up to 27 more.
if read1($00FFD5) == $23
    sa1rom
    !sa1 = 1
else
    lorom
    !sa1 = 0
    assert read1($00FFD5) == $20 || read1($00FFD5) == $30, "Expected LoROM or SA-1 Pack"
endif

macro number()                  ; A = the sprite's number, $9E,x
if !sa1
    lda ($B4)                   ; the pack's pointer to this slot's
else
    lda $9E,x
endif
endmacro

; Check the original code before replacing it: its base-31 sum modulo 2^31.
!sum = 0
!pos #= $03A118
while !pos < $03A259
    !sum #= (((!sum*31)+read1(!pos))&$7FFFFFFF)
    !pos #= !pos+1
endwhile
if !sa1
    assert !sum == $24A60353, "Unexpected SA-1 Pack code at $03A118"
else
    assert !sum == $6552A561, "Unexpected SMW code at $03A118"
endif

!bowser = $A259                 ; BowserFight, which pulls the data bank and returns by itself

org $03A118
Bank3Main:
    phb
    phk
    plb
    %number()
    sec
    sbc #$A0
    cmp #$C9-$A0
    bcs .below
    asl
    tay
    pea .done-1                 ; where the routine's RTS comes back to
    lda Routines+1,y
    pha
    lda Routines,y
    pha
    rts                         ; to the routine: the table holds addresses less one
.done
    plb
    rtl

.below
    %number()
    cmp #$51
    bne +
    jsr $C34C                   ; Ninji
    bra .done
+   cmp #$1B
    bne +
    jsr $8012                   ; football
    bra .done
+   cmp #$7A
    bne +
    jsr $C816                   ; fireworks
    bra .done
+   cmp #$7C
    bne +
    jsr $AC97                   ; Princess Peach
    bra .done
+   jmp !bowser

Bowser:                         ; the numbers SMW has no comparison for end at his fight
    pla                         ; .done is not where it returns to
    pla
    jmp !bowser

Routines:                       ; $A0-$C8
    dw Bowser-1, $B163-1, $B2A9-1, Bowser-1, Bowser-1, Bowser-1, Bowser-1, Bowser-1
    dw $9F38-1, $9890-1, $96F6-1, $9517-1, $9423-1, $9423-1, $9065-1, Bowser-1
    dw $8F7A-1, $9284-1, $9214-1, $8EEC-1, Bowser-1, Bowser-1, $8F75-1, $8C2F-1
    dw $8C2F-1, $8D6F-1, $8DBB-1, $8E79-1, $8A3C-1, $8958-1, $88A3-1, $8770-1
    dw $86FF-1, $85F6-1, $84CA-1, $852F-1, $8454-1, $8087-1, $C4DC-1, $C30F-1
    dw $C1F5-1
assert pc() <= $03A259
