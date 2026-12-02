-- Vaxel Game Translator - UE4SS Subtitle Pipe Adapter (Unreal Engine 4 / 5)
-- Taruh folder ini di: <GameDir>\Binaries\Win64\Mods\VaxelSubtitlePipe\Scripts\main.lua
-- Pastikan game offline / tanpa Anti-Cheat ("has_anticheat": false).

local PIPE_PATH = "\\\\.\\pipe\\GameTranslatorPipe"
local last_sent_text = ""

local function send_to_pipe(text)
    if not text or text == "" or text == last_sent_text then
        return
    end

    -- Bersihkan newline agar 1 baris = 1 pesan di Named Pipe
    local sanitized = text:gsub("[\r\n]+", " "):match("^%s*(.-)%s*$")
    if sanitized == "" or sanitized == last_sent_text then
        return
    end

    local pipe = io.open(PIPE_PATH, "w")
    if pipe then
        pipe:write(sanitized .. "\n")
        pipe:flush()
        pipe:close()
        last_sent_text = sanitized
    end
end

-- Hook umum UTextBlock::SetText pada widget UMG Subtitle Unreal Engine
RegisterHook("/Script/UMG.TextBlock:SetText", function(Context, InText)
    local widget = Context:get()
    if widget and widget:IsValid() then
        local name = widget:GetFName():ToString()
        if string.find(string.lower(name), "subtitle") or string.find(string.lower(name), "dialogue") then
            local ok, str = pcall(function() return InText:get():ToString() end)
            if ok and str then
                send_to_pipe(str)
            end
        end
    end
end)

print("[VaxelSubtitlePipe] UE4SS Hook loaded -> " .. PIPE_PATH)
