use std::{env, fs, path::Path};

fn main() {
    // Keep cached builds in sync with the bundle and the embedded window/tray icons.
    for icon in ["icon.ico", "icon.icns", "icon.png", "tray-macos.png"] {
        println!("cargo:rerun-if-changed=../assets/{icon}");
    }
    if env::var("CARGO_CFG_TARGET_OS").as_deref() == Ok("macos") {
        println!("cargo:rerun-if-changed=src/dock.m");
        println!("cargo:rerun-if-changed=src/platform.m");
        cc::Build::new()
            .files(["src/dock.m", "src/platform.m"])
            .flag("-fobjc-arc")
            .compile("pilite_dock");
        println!("cargo:rustc-link-lib=framework=AppKit");
        println!("cargo:rustc-link-lib=framework=SystemConfiguration");
        println!("cargo:rustc-link-lib=framework=WebKit");
    }
    let dist = Path::new("../dist");
    if env::var("PROFILE").as_deref() == Ok("debug") {
        fs::create_dir_all(dist.join("runtime")).unwrap();
    } else {
        assert!(
            dist.join("runtime/session.mjs").exists(),
            "请先运行 npm run resources"
        );
    }

    // Tauri 在当前目录读取 Cargo.toml 并写入 gen/schemas，生成物统一留在 dist。
    fs::copy("Cargo.toml", dist.join("Cargo.toml")).unwrap();
    env::set_current_dir(dist).unwrap();
    tauri_build::try_build(tauri_build::Attributes::new().config_path("../client/tauri.conf.json"))
        .expect("Tauri 构建失败");
}
