# 参与贡献

感谢你愿意改进 KeyPulse。

## 提 Issue

- **Bug**：写清楚 Windows 版本、KeyPulse 版本（设置页底部）、目标程序、发送方式，以及复现步骤。`%APPDATA%\KeyPulse\error.log` 如果存在，也请附上。
- **功能建议**：说明你想解决的问题和使用场景。

## 提 Pull Request

1. Fork 后从 `main` 新建分支，例如 `fix/background-send`。
2. 保持改动聚焦，一个 PR 只做一件事。
3. 确认 `dotnet build KeyPulse.sln -c Release` 没有错误和警告，并在 Windows 上实际运行过。
4. 用户能感知的变化写进 `CHANGELOG.md` 的 `[Unreleased]` 部分。
5. 提交信息建议使用 [Conventional Commits](https://www.conventionalcommits.org/zh-hans/)，例如 `fix: 后台模式下组合键丢失`。

## 代码风格

- 遵循仓库里的 `.editorconfig`。
- 界面文字用简体中文，说清楚做什么，不卖弄术语。
- 新颜色和样式放进 `Themes/Theme.xaml`，不要在页面里写死。
