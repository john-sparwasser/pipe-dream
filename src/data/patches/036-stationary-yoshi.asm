; Keep waiting Yoshi still
; Stops an unmounted Yoshi from hopping in place while waiting for a rider.
; Extracted from Tweaks v1.1 (2025-07-19), #36.
asar 1.90

if read1($00FFD5) == $23
    sa1rom
else
    lorom
endif

macro Tweak_36_DisableStationaryYoshiHop()
    org $01ECFE
        db $00
endmacro

%Tweak_36_DisableStationaryYoshiHop()
