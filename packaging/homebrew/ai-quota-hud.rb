cask "ai-quota-hud" do
  version "1.2.0"
  sha256 :no_check

  url "https://github.com/Taluv/ai-quota-hud/releases/download/v#{version}/AIQuotaHUD-macos-arm64.zip"
  name "AI Quota HUD"
  desc "Lightweight corner overlay for Antigravity, Claude Code & Codex CLI quotas"
  homepage "https://github.com/Taluv/ai-quota-hud"

  livecheck do
    url :url
    strategy :github_latest
  end

  app "AIQuotaHUD.app"

  zap trash: [
    "~/Library/Application Support/AIQuotaHUD",
    "~/Library/LaunchAgents/com.taluv.ai-quota-hud.plist",
  ]
end
