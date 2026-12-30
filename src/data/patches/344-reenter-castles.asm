; Re-enter destroyed castles normally
; Lets Mario enter a destroyed castle with A, B, X or Y on the overworld.
; Extracted from Tweaks v1.1 (2025-07-19), #344.
asar 1.90

if read1($00FFD5) == $23
    sa1rom
else
    lorom
endif

macro Tweak_344_EnterDestroyedCastleLikeNormalLevel()
    org $049141
        LDA $18
        ORA $16
        AND #$C0
        BEQ $07
endmacro

%Tweak_344_EnterDestroyedCastleLikeNormalLevel()
