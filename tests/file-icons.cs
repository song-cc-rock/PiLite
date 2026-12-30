#!/usr/bin/env dotnet
#:property TargetFramework=net10.0-windows
#:property UseWPF=true
#:property PublishAot=false
#:include ../src/Icon.cs
#:include ../src/Theme.cs

using System.Windows;
using PiLite;

class FileIconsTest
{
    [STAThread]
    static void Main()
    {
        _ = new Application();
        Theme.Apply("浅色");
        var icon = new Icon { Width = 13, Height = 13 };
        foreach (var (path, kind) in new[]
        {
            (@"D:\项目\.env.development.local", "env"), (".env.json", "env"), ("src/env.d.ts", "typescript"),
            ("main.TS", "typescript"), ("babel.config.js", "config"), ("tailwind.config.mjs", "config"),
            ("eslint.config.js", "eslint"), ("next.config.ts", "next"), ("package.json", "json"),
            ("package-lock.json", "npmLock"), ("bun.lock", "bunLock"), ("Dockerfile.prod", "docker"),
            (".gitignore", "git"), ("index.html", "html"), ("release.yml", "yaml"), ("build.ps1", "powershell"),
            ("installer.nsi", "package"), ("LICENSE", "license"), ("App.xaml", "markup"), ("App.xaml.cs", "csharp"), ("PiLite.csproj", "project"),
            ("README.md", "markdown"), ("config.toml", "toml"), ("App.vue", "file"), ("a.xml", "file")
        })
        {
            icon.Kind = Icon.FileKind(path);
            if (icon.Kind != kind) throw new Exception($"图标不匹配 {path}");
        }
        foreach (string ext in "tsx js jsx py css scss yaml sh rs go sql gql tf docx pdf lock".Split(' '))
        {
            icon.Kind = Icon.FileKind("demo." + ext);
            if (icon.Kind == "file") throw new Exception($"缺少图标 {ext}");
        }
        icon.Kind = "folder";
        icon.Kind = "folderOpen";
        Theme.Apply("深色");
        if (icon.Stroke != Theme.Muted) throw new Exception("图标未跟随主题");
        Console.WriteLine("文件图标匹配和矢量路径验证通过");
    }
}
