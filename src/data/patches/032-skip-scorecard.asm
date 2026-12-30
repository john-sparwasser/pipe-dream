; Skip the course-clear scorecard
; Skips the course-clear panel and its time-bonus tally.
; Extracted from Tweaks v1.1 (2025-07-19), #32.
asar 1.90

if read1($00FFD5) == $23
    sa1rom
else
    lorom
endif

macro Tweak_32_DisableScorecard()
    org $05CC66
        rts
endmacro

%Tweak_32_DisableScorecard()
