; Correct the Layer 3 cave palette
; Makes two cave background tiles use the same palette as their neighbors on Layer 3.
; Extracted from Tweaks v1.1 (2025-07-19), #49.
asar 1.90

if read1($00FFD5) == $23
    sa1rom
else
    lorom
endif

macro Tweak_49_CaveLayer3BackgroundTilesFix()
    org $05A312
        db $15

    org $05A4B2
        db $15
endmacro

%Tweak_49_CaveLayer3BackgroundTilesFix()
