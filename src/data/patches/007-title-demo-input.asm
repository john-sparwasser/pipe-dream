; Stop the title-screen demo
; Clears the recorded controller input so Mario no longer follows the title-screen demo route.
; Extracted from Tweaks v1.1 (2025-07-19), #7.
asar 1.90

if read1($00FFD5) == $23
    sa1rom
else
    lorom
endif

macro Tweak_7_DisableTitleScreenMovement()
    org $009C82
        NOP
        LDA #$00
endmacro

%Tweak_7_DisableTitleScreenMovement()
