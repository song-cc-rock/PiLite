use std::{env, fs, path::Path};

fn main() {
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
