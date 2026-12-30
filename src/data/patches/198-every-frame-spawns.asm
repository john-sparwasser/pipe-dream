; Check sprite spawns every frame
; Checks for level sprites entering the loading area every frame instead of every other frame.
; Extracted from Tweaks v1.1 (2025-07-19), #198.
asar 1.90

if read1($00FFD5) == $23
    sa1rom
else
    lorom
endif

macro Tweak_198_RemoveSpriteSpawnFramerule()
    org $02A7FF
    db $00
endmacro

%Tweak_198_RemoveSpriteSpawnFramerule()
