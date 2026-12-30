; Give Fishbones a fixed start
; Sets each Fishbone’s initial acceleration timer to 15 frames instead of a random value from 0 to 31.
; Extracted from Tweaks v1.1 (2025-07-19), #57.
asar 1.90

if read1($00FFD5) == $23
    sa1rom
else
    lorom
endif

macro Tweak_57_RemoveFishboneSpawnRandomness(delay)
    ; delay is the number of frames fishbone spends in its initial acceleration phase before beginning to decelerate
    ; SMW normally uses a random value from 0 to 31
    ; subsequent phases are 48

    org $01858E
      LDA.b #<delay>
      BRA $02

    ; original bytes: $22,$F9,$AC,$01  (JSL $01ACF9)
endmacro

%Tweak_57_RemoveFishboneSpawnRandomness(15)
