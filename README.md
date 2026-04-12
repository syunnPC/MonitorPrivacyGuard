# Monitor Privacy Guard

Windows 11 向けのモニター別プライバシー保護ツールです。

## 実装済み

- WinUI 3 設定画面
- C++20 Win32 DLL に分離した保護 Core
- 実行中アプリ一覧からの保護対象登録
- EXE パス指定での保護対象登録
- 論理スクリーン列挙
- ホワイトリスト / ブラックリスト方式
- 対象ウィンドウと禁止スクリーンの交差領域算出
- Win32 layered window による単色オーバーレイ
- WinEvent hook + 低頻度ポーリングによる追従
- 追従スピード（評価間隔）の設定
- 通知領域常駐とメニュー
- JSON 設定保存
- JSON Lines ログ出力

## 現在の境界

設計書では UI と Core の別プロセス構成を最終形としていますが、現時点の MVP は WinUI プロセスから `MonitorPrivacyGuard.Core.dll` を P/Invoke で呼び出します。Named Pipe による Core 常駐 EXE 化は次段階の作業です。

ぼかしと疑似透明エフェクトに対応しています（疑似透明は保護対象ウィンドウより下位 Z オーダーのデスクトップ/アプリ描画を再合成します）。

## ビルド

Visual Studio または Developer PowerShell で MSBuild を使います。

```powershell
msbuild MonitorPrivacyGuard.slnx -restore /p:Configuration=Debug /p:Platform=x64 /m
```

`.vcxproj` を含むため、`dotnet build` ではなく Visual Studio の MSBuild を使用してください。

## 実行

```powershell
.\MonitorPrivacyGuard\bin\x64\Debug\net8.0-windows10.0.26100.0\win-x64\MonitorPrivacyGuard.exe
```

設定とログは `%LOCALAPPDATA%\MonitorPrivacyGuard` に保存されます。
