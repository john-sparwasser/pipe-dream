-- Retry System 2.2.0 defaults, with the stock map and level $105.
-- Use a fresh save. Force a fall, choose Retry, and check that the level resumes.
if T.rb(0x00FFD5) == 0x23 then T.sa1() end
local ram = T.isSa1 and 0x40A400 or 0x7FB400
local prompt, respawn, playing = false, false, 0

T.inLevel105(function(n)
    T.hold{}
    if T.rw(ram + 0x2A) ~= 42069 then T.fail(1); return end  -- WRAM canary
    if n == 50 then
        if T.rb(T.ram(0x13BF)) ~= 0x29 then T.fail(2); return end
        T.wb(T.ram(0x97), 2)
    end
    if n <= 50 then return end
    if T.onOverworld() then T.fail(3); return end
    if T.rb(ram + 0x0C) == 2 then
        prompt = true
        T.hold{a = n % 8 < 3}
    end
    local loading = T.rb(ram + 5) ~= 0
    if prompt and loading then respawn = true end
    if respawn and not loading and T.inLevel() and T.rb(T.ram(0x71)) == 0 and T.rb(T.ram(0x13BF)) == 0x29 then
        playing = playing + 1
        if playing == 20 then T.report(100); return end
    else
        playing = 0
    end
    if n >= 520 then T.fail(not prompt and 4 or not respawn and 5 or 6) end
end)
