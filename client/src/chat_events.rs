//! Project Pi RPC events onto what chatRuntime and chatMessages actually use.
//! Do this before Tauri serializes a second copy into the WebView. The Node
//! session, model context and persisted JSONL always keep the original data.
use serde_json::Value;

// The catalog can contain private HTTP headers, endpoint configuration and
// pricing tables. Only the model picker and supportedLevels need this data.
fn display_model(model: &mut Value) {
    if let Some(fields) = model.as_object_mut() {
        fields.retain(|key, _| {
            matches!(
                key.as_str(),
                "id" | "provider" | "name" | "input" | "reasoning" | "thinkingLevelMap"
            )
        });
    }
}

fn tool_input(input: &mut Value) {
    if let Some(args) = input.as_object_mut() {
        args.retain(|key, _| {
            matches!(
                key.as_str(),
                "command" | "path" | "pattern" | "query" | "url" | "agent" | "task"
            )
        });
    }
}

fn message_for_display(message: &mut Value) {
    // Keep user attachments. Tool images only render a placeholder, and a
    // completed tool call needs its label, not the file contents it wrote.
    if message["role"] == "user" {
        return;
    }
    if let Some(details) = message.get_mut("details").and_then(Value::as_object_mut) {
        details.retain(|key, _| key == "trace");
    }
    if let Some(parts) = message.get_mut("content").and_then(Value::as_array_mut) {
        parts.retain(|part| part["redacted"] != true);
        for part in parts {
            match part["type"].as_str() {
                Some("image") => {
                    *part = serde_json::json!({"type": "image"});
                }
                Some("thinking") => {
                    // parseMessage extracts public summaries from thinkingSignature.
                    if let Some(fields) = part.as_object_mut() {
                        fields.remove("thinking");
                    }
                }
                Some("toolCall") => {
                    if let Some(input) = part.get_mut("arguments") {
                        tool_input(input);
                    }
                }
                _ => {}
            }
        }
    }
}

// Same leaf walk as branch() in chatMessages. Keep the links through non-message
// entries (model changes, compactions, etc.) but not their payloads or siblings.
fn active_branch(data: &mut Value) {
    let mut leaf = data["leafId"].as_str().map(str::to_owned);
    let Some(entries) = data.get_mut("entries").and_then(Value::as_array_mut) else {
        return;
    };
    entries.reverse();
    entries.retain_mut(|entry| {
        if leaf.is_none() || entry["id"].as_str() != leaf.as_deref() {
            return false;
        }
        leaf = entry["parentId"].as_str().map(str::to_owned);
        if let Some(fields) = entry.as_object_mut() {
            fields.retain(|key, _| matches!(key.as_str(), "id" | "parentId" | "message"));
            if let Some(message) = fields.get_mut("message") {
                message_for_display(message);
            }
        }
        true
    });
    entries.reverse();
}

pub fn for_webview(mut event: Value) -> Option<Value> {
    match event["type"].as_str() {
        // Pi repeats entire messages (including images) in these lifecycle events.
        // The UI uses message_end for the final text and agent_settled for the queue.
        Some("message_start" | "turn_end" | "agent_end") => return None,
        Some("entry_appended") if event["entry"]["kind"] != "cache_warm" => return None,
        Some("message_update") => {
            let update = &event["assistantMessageEvent"];
            if !matches!(
                update["type"].as_str(),
                Some("text_delta" | "thinking_start")
            ) {
                return None;
            }
            event.as_object_mut()?.remove("usage");
        }
        Some("message_end") => {
            if event["message"]["role"] == "user" {
                return None; // Already inserted on submit.
            }
            message_for_display(event.get_mut("message")?);
        }
        Some("tool_execution_start") => {
            if let Some(input) = event.get_mut("args") {
                tool_input(input);
            }
        }
        Some("tool_execution_update") if event["toolName"] != "Agent" => return None,
        Some("tool_execution_end") => {
            event.as_object_mut()?.remove("result");
        }
        Some("response") if event["success"] == true => match event["command"].as_str() {
            Some("get_entries") => active_branch(&mut event["data"]),
            Some("get_available_models") => {
                if let Some(models) = event
                    .pointer_mut("/data/models")
                    .and_then(Value::as_array_mut)
                {
                    models.iter_mut().for_each(display_model);
                }
            }
            Some("get_state" | "cycle_model") => {
                if let Some(model) = event.pointer_mut("/data/model") {
                    display_model(model);
                }
            }
            Some("set_model") => display_model(&mut event["data"]),
            _ => {}
        },
        _ => {} // Never filter approval requests, errors or command acknowledgements.
    }
    Some(event)
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::json;

    #[test]
    fn forwards_decisions_and_final_events_but_not_duplicate_output() {
        for event in [
            json!({"type":"extension_ui_request","method":"confirm","id":"id","message":"write?"}),
            json!({"type":"response","command":"get_entries","id":"id","success":false,"error":"bad"}),
            json!({"type":"agent_settled","aborted":true}),
            json!({"type":"tool_execution_update","toolName":"Agent","partialResult":{"details":{"tokens":9}}}),
            json!({"type":"entry_appended","entry":{"type":"usage","kind":"cache_warm"}}),
        ] {
            assert_eq!(for_webview(event.clone()), Some(event));
        }
        for event in [
            json!({"type":"message_update","assistantMessageEvent":{"type":"thinking_delta"}}),
            json!({"type":"entry_appended","entry":{"type":"message"}}),
            json!({"type":"tool_execution_update","toolName":"bash"}),
            json!({"type":"agent_end"}),
        ] {
            assert!(for_webview(event).is_none());
        }
        let delta = json!({"type":"text_delta","delta":"hello"});
        let packet =
            for_webview(json!({"type":"message_update","usage":{},"assistantMessageEvent":delta}))
                .unwrap();
        assert_eq!(
            packet,
            json!({"type":"message_update","assistantMessageEvent":delta})
        );
    }

    #[test]
    fn model_responses_keep_capabilities_but_drop_headers() {
        let display = json!({"provider":"qa","id":"demo","name":"Demo","input":["text","image"],
            "reasoning":true,"thinkingLevelMap":{"high":null}});
        let mut model = display.clone();
        model["headers"] = json!({"authorization":"private"});
        for (command, data, expected) in [
            (
                "get_state",
                json!({"model":model,"messageCount":2}),
                json!({"model":display,"messageCount":2}),
            ),
            (
                "get_available_models",
                json!({"models":[model]}),
                json!({"models":[display]}),
            ),
            ("set_model", model, display),
        ] {
            let event = json!({"type":"response","command":command,"success":true,"data":data});
            assert_eq!(for_webview(event).unwrap()["data"], expected);
        }
    }

    #[test]
    fn branch_keeps_links_user_images_and_tool_labels() {
        let packet = for_webview(json!({"type":"response","command":"get_entries","success":true,
            "data":{"leafId":"d","entries":[
                {"id":"a","message":{"role":"user","content":[{"type":"image","data":"picture"}]}},
                {"id":"b","parentId":"a","type":"model_change","metadata":"unused"},
                {"id":"other","parentId":"b","message":{"role":"user","content":"unused"}},
                {"id":"c","parentId":"b","message":{"role":"assistant","content":[
                    {"type":"thinking","thinking":"unused","thinkingSignature":"summary"},
                    {"type":"toolCall","id":"1","name":"write","arguments":{"path":"a","content":"unused"}}]}},
                {"id":"d","parentId":"c","message":{"role":"toolResult","toolCallId":"1",
                    "content":[{"type":"image","data":"unused"}],"details":{"trace":["ok"],"extra":"unused"}}}
            ]}})).unwrap();
        let rows = &packet["data"]["entries"];
        assert!(!rows.to_string().contains("unused"));
        assert_eq!(rows[0]["message"]["content"][0]["data"], "picture");
        assert_eq!(rows[1], json!({"id":"b","parentId":"a"}));
        assert_eq!(
            rows[2]["message"]["content"][0]["thinkingSignature"],
            "summary"
        );
        assert_eq!(rows[2]["message"]["content"][1]["arguments"]["path"], "a");
        assert_eq!(rows[3]["message"]["details"]["trace"][0], "ok");
    }
}
