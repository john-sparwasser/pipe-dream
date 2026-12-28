; Pipe Dream's per-level song (Lunar Magic's "bypass music header setting"): a level may play any song, not only one of the
; header's eight. Assembled after snes.asm, or alone when the project has no music of its own (SMW's engine then plays the song).
; Our own hook and table: Lunar Magic neither reads nor writes them. data/LevelMusic.cs adds the table, LevelSongs, one
; byte per level (0: the header's), and defines !HighSong. LoROM or SA-1.
;
; !HighSong: $0DDA, where SMW keeps the level's song, has flags in bits 6 and 7, and $00972B plays nothing from $40 up. So a song
; numbered $40 or more goes through $0DDA as !HighSong, a number under $40 no song has, and snes.asm's NMI puts the level's real one
; back from !LevelSong. 0 when no level needs it.
!addr = $0000
if read1($00FFD5) == $23
    sa1rom
    !addr = $6000
endif
!LevelSong = $1DFF|!addr                ; the old sound code's own, which snes.asm replaces (unused when !HighSong is 0)

org $058551                             ; the header's third byte: LDA.l LevelMusicTable,x
    JSL LevelMusic

freecode
; X = the header's pick, 8-bit A/X/Y. Returns A = the song; SMW then compares it with $0DDA, to not restart a song that plays.
LevelMusic:
    PHX
    REP #$10
    LDX $010B|!addr                     ; the level being loaded
    LDA.l LevelSongs,x
    SEP #$10
    PLX
    CMP #$00
    BNE +
    LDA.l $0584DB,x
+
if !HighSong
    CMP #$40
    BCC .done
    CMP !LevelSong
    STA !LevelSong                      ; (leaves the flags)
    BEQ .same
    LDA $0DDA|!addr                     ; !HighSong there means another level's song: forget it, so SMW sees a new one. Bit 7
    AND #$80                            ; (the star or a P-switch plays over it) stays
    STA $0DDA|!addr
.same:
    LDA #!HighSong
.done:
endif
    RTL
