; Check Yellow Koopa jumps every frame
; Lets Yellow Koopas check for incoming kicked shells every frame instead of once every four frames.
; Extracted from Tweaks v1.1 (2025-07-19), #47.
asar 1.90

if read1($00FFD5) == $23
    sa1rom
else
    lorom
endif

macro Tweak_47_RemoveYellowKoopaJumpFramerule()
    org $018898
        bra $05
endmacro

%Tweak_47_RemoveYellowKoopaJumpFramerule()
