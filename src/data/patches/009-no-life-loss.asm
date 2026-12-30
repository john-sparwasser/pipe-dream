; Keep lives after death
; Stops the game from subtracting a life when Mario or Luigi dies.
; Extracted from Tweaks v1.1 (2025-07-19), #9.
asar 1.90

if read1($00FFD5) == $23
    sa1rom
else
    lorom
endif

macro Tweak_9_RemoveLives()
    ; Retry System already disables the life decrement here.
    if read3($00D0D8) != $EAEAEA
        org $00D0D8
            NOP #3
    endif
endmacro

%Tweak_9_RemoveLives()
