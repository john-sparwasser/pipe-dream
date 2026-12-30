; Disable life sharing
; Prevents players from opening the life-transfer menu on the overworld in a two-player game.
; Extracted from Tweaks v1.1 (2025-07-19), #53.
asar 1.90

if read1($00FFD5) == $23
    sa1rom
else
    lorom
endif

macro Tweak_53_DisableExchangingLivesWith2ndPlayer()
    org $048370
    BRA $03
endmacro

%Tweak_53_DisableExchangingLivesWith2ndPlayer()
