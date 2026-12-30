; Preserve active HDMA effects
; Keeps existing HDMA channels enabled when the game changes effects, such as message boxes and spotlights.
; Extracted from Tweaks v1.1 (2025-07-19), #39.
asar 1.90

if read1($00FFD5) == $23
    sa1rom
else
    lorom
endif

macro Tweak_39_HDMABreakFix()
    org $05B129
        nop #3

    org $05B296
        db $0C

    org $00CB0C
        db $0C

    org $009CAD
        nop #3

    org $0092EA
        db $0C

    org $0CAB98
        db $0C

    org $04DB99
        db $0C

    org $04F40D
        nop #3

    org $00C5CE
        nop #3

    org $03C511
        db $0C
endmacro

%Tweak_39_HDMABreakFix()
