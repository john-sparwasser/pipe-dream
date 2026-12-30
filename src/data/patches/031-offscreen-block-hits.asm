; Let kicked sprites hit offscreen blocks
; Lets active kicked sprites such as shells trigger blocks near the screen edge and offscreen.
; Extracted from Tweaks v1.1 (2025-07-19), #31.
asar 1.90

if read1($00FFD5) == $23
    sa1rom
else
    lorom
endif

macro Tweak_31_KickedSpritesHitBlocksOffscreen()
    org $0199A6
        bra $0F
endmacro

%Tweak_31_KickedSpritesHitBlocksOffscreen()
