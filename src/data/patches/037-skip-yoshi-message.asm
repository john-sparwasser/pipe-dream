; Skip Yoshi’s rescue message
; Skips the thank-you message when Yoshi first hatches on Yoshi’s Island.
; Extracted from Tweaks v1.1 (2025-07-19), #37.
asar 1.90

if read1($00FFD5) == $23
    sa1rom
else
    lorom
endif

macro Tweak_37_RemoveYoshisRescueMessage()
    org $01EC36
        db $80
endmacro

%Tweak_37_RemoveYoshisRescueMessage()
