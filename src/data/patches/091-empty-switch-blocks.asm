; Disable items in yellow and green ! blocks
; Stops filled yellow and green ! blocks from releasing mushrooms or feathers when struck.
; Extracted from Tweaks v1.1 (2025-07-19), #91.
asar 1.90

if read1($00FFD5) == $23
    sa1rom
else
    lorom
endif

macro Tweak_91_DisableBlockItems()
    org $00F17B
    db $80
endmacro

%Tweak_91_DisableBlockItems()
