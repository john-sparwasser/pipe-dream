; Stop climbing after losing rope contact
; Clears the climbing state when a wall interrupts contact with a line-guided rope.
; Extracted from Tweaks v1.1 (2025-07-19), #202.
asar 1.90

if read1($00FFD5) == $23
    sa1rom
else
    lorom
endif

macro Tweak_202_RopeAirClimbingFix()
    org $01D9F8
    db $0A
endmacro

%Tweak_202_RopeAirClimbingFix()
