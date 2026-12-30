; Skip player selection
; Goes straight from file selection to a one-player game.
; Extracted from Tweaks v1.1 (2025-07-19), #21.
asar 1.90

if read1($00FFD5) == $23
    sa1rom
else
    lorom
endif

macro Tweak_21_SkipPlayerSelectMenuOneOrTwoPlayersOnly(players)
    org $009D25
        db $00

    org $009DFA
        ldx.b #<players>
        bra ?+

    org $009E0D
    ?+
endmacro

%Tweak_21_SkipPlayerSelectMenuOneOrTwoPlayersOnly(00)
