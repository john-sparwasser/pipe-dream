; Check Mario, fireball and cape hits every frame
; Checks Mario against sprites, fireballs against sprites, and cape hits against sprites and projectiles every frame.
; Extracted from Tweaks v1.1 (2025-07-19), #33.
asar 1.90

if read1($00FFD5) == $23
    sa1rom
else
    lorom
endif

macro Tweak_33_RemoveInteractionFramerules()
    org $02A0B2
        db $00

    org $01A7EF
        db $00

    org $029500
        db $00

endmacro

%Tweak_33_RemoveInteractionFramerules()
