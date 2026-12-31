fn main() {
    // A dev checkout resolves the runtime directly from the repository. Only
    // packaging needs the full, target-specific runtime resource directory.
    if std::env::var("PROFILE").as_deref() == Ok("debug") {
        std::fs::create_dir_all("runtime").expect("runtime directory");
    } else {
        assert!(
            std::path::Path::new("runtime/session.mjs").exists(),
            "Run npm run resources first"
        );
    }
    tauri_build::build()
}
