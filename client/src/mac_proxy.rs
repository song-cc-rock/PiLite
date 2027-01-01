use serde_json::Value;
use std::{
    env,
    ffi::{c_char, CStr},
    net::Ipv6Addr,
};
use tokio::process::Command;

fn address(settings: &Value, protocol: &str) -> Option<String> {
    let enabled = &settings[format!("{protocol}Enable")];
    if enabled != true && enabled != 1 {
        return None;
    }
    let host = settings[format!("{protocol}Proxy")].as_str()?.trim();
    let port = u16::try_from(settings[format!("{protocol}Port")].as_u64()?).ok()?;
    if host.is_empty() || port == 0 {
        return None;
    }
    // HTTPSProxy denotes the destination protocol; CONNECT still uses an HTTP proxy.
    let host = if let Ok(ip) = host.parse::<Ipv6Addr>() {
        format!("[{ip}]")
    } else if host
        .bytes()
        .all(|c| c.is_ascii_alphanumeric() || b".-_".contains(&c))
    {
        host.to_owned()
    } else {
        return None;
    };
    let url = tauri::Url::parse(&format!("http://{host}:{port}")).ok()?;
    Some(url.to_string())
}

fn routes(cmd: &mut Command, settings: &Value, bypass: &str) {
    let http = address(settings, "HTTP");
    let https = address(settings, "HTTPS");
    if http.is_none() && https.is_none() {
        return;
    }
    if let Some(url) = http {
        cmd.env("HTTP_PROXY", url);
    }
    if let Some(url) = https {
        cmd.env("HTTPS_PROXY", url);
    }
    let mut exceptions = vec!["localhost", "127.0.0.1", "::1", "[::1]"];
    if !bypass.is_empty() {
        exceptions.push(bypass);
    }
    if let Some(items) = settings["ExceptionsList"].as_array() {
        exceptions.extend(
            items
                .iter()
                .filter_map(Value::as_str)
                .filter(|s| !s.is_empty() && !s.contains([',', '\0', '\n', '\r'])),
        );
    }
    cmd.env_remove("no_proxy")
        .env("NO_PROXY", exceptions.join(","))
        .env("PILITE_PROXY", "system");
}

pub fn apply(cmd: &mut Command) {
    // Existing command-line overrides keep priority; never change the parent environment.
    if ["http_proxy", "https_proxy", "HTTP_PROXY", "HTTPS_PROXY"]
        .iter()
        .any(|k| env::var_os(k).is_some())
    {
        return;
    }
    extern "C" {
        fn pilite_proxy_settings() -> *mut c_char;
    }
    let raw = unsafe { pilite_proxy_settings() };
    if raw.is_null() {
        return;
    }
    let settings = unsafe {
        let value = serde_json::from_slice::<Value>(CStr::from_ptr(raw).to_bytes());
        nix::libc::free(raw.cast());
        value
    };
    if let Ok(settings) = settings {
        let bypass = env::var("no_proxy")
            .or_else(|_| env::var("NO_PROXY"))
            .unwrap_or_default();
        routes(cmd, &settings, &bypass);
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::json;
    #[test]
    fn system_routes_preserve_loopback_and_exclusions() {
        let mut cmd = Command::new("unused");
        routes(
            &mut cmd,
            &json!({"HTTPSEnable":1,"HTTPSProxy":"::1","HTTPSPort":8080,
            "HTTPEnable":true,"HTTPProxy":"proxy.test","HTTPPort":3128,"ExceptionsList":["*.local","intranet"]}),
            "old.test",
        );
        let vars: std::collections::HashMap<_, _> = cmd
            .as_std()
            .get_envs()
            .filter_map(|(k, v)| Some((k.to_str()?, v?.to_str()?)))
            .collect();
        assert_eq!(vars["HTTPS_PROXY"], "http://[::1]:8080/");
        assert_eq!(vars["HTTP_PROXY"], "http://proxy.test:3128/");
        assert_eq!(
            vars["NO_PROXY"],
            "localhost,127.0.0.1,::1,[::1],old.test,*.local,intranet"
        );
    }
    #[test]
    fn skip_disabled_invalid_or_credentialed_routes() {
        for (enabled, host, port) in [
            (0, "host", 3128),
            (1, "host", 0),
            (1, "host", 65536),
            (1, "user@host", 80),
            (1, "x/path", 80),
        ] {
            assert!(address(
                &json!({"HTTPEnable":enabled,"HTTPProxy":host,"HTTPPort":port}),
                "HTTP"
            )
            .is_none());
        }
    }
}
