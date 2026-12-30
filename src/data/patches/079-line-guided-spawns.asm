; Correct line-guided sprite placement
; Stops affected line-guided sprites from starting 320 pixels to the left of their placed position.
; Extracted from Tweaks v1.1 (2025-07-19), #79.
asar 1.90

if read1($00FFD5) == $23
    sa1rom
else
    lorom
endif

macro Tweak_79_LineGuidedSpritesSpawnFix()
    org $01D6FA
        db $00

    org $01D701
        db $00
endmacro

%Tweak_79_LineGuidedSpritesSpawnFix()
