; Check explosion hits throughout the blast
; Runs the sprite and Mario contact routines throughout a Bob-omb explosion, including its early and late frames.
; Extracted from Tweaks v1.1 (2025-07-19), #34.
asar 1.90

if read1($00FFD5) == $23
    sa1rom
else
    lorom
endif

macro Tweak_34_NoBombExplosionFramerules()
    org $0280A8
        bra $05

    org $0280B2
        bra $08
endmacro

%Tweak_34_NoBombExplosionFramerules()
