; Hide the overworld life counter
; Hides the current player’s life count on the overworld map.
; Extracted from Tweaks v1.1 (2025-07-19), #68.
asar 1.90

if read1($00FFD5) == $23
    sa1rom
else
    lorom
endif

macro Tweak_68_DisableOverworldLives()
    org $05DBF2
        rtl
endmacro

%Tweak_68_DisableOverworldLives()
