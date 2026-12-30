; Correct throw-block splashes
; Fixes misplaced water splashes when Mario picks up a blue throw block.
; Extracted from Tweaks v1.1 (2025-07-19), #108.
asar 1.90

if read1($00FFD5) == $23
    sa1rom
else
    lorom
endif

macro Tweak_108_ThrowBlockSplashFix()
    org $028648
        db $A5
endmacro

%Tweak_108_ThrowBlockSplashFix()
