; Keep held items during power changes
; Lets Mario keep carrying a shell or other item while growing, shrinking or changing power-ups.
; Extracted from Tweaks v1.1 (2025-07-19), #82.
asar 1.90

if read1($00FFD5) == $23
    sa1rom
else
    lorom
endif

macro Tweak_82_PreventDroppingItemsWhenPoweringUpdown()
    org $019FE6
        db $05
endmacro

%Tweak_82_PreventDroppingItemsWhenPoweringUpdown()
