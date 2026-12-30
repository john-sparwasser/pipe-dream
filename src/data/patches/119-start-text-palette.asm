; Correct the S in START
; Gives the S in the level-start message the same palette as the surrounding letters. Prepared bases already include this fix.
; Extracted from Tweaks v1.1 (2025-07-19), #119.
asar 1.90

if read1($00FFD5) == $23
    sa1rom
else
    lorom
endif

macro Tweak_119_SLetterWithMisplacedPaletteFix()
    if read1($00913F) != $34
        org $00913F
            db $34
    endif

    if read1($009170) != $F4
        org $009170
            db $F4
    endif
endmacro

%Tweak_119_SLetterWithMisplacedPaletteFix()
