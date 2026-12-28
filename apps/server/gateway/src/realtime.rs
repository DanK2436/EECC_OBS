//! /realtime/v1/websocket : le protocole « Phoenix » que les applications parlent déjà.

use futures_util::{SinkExt, StreamExt};
use serde_json::{json, Value};
use std::sync::Arc;
use std::time::Duration;
use tokio::io::{AsyncRead, AsyncWrite};
use tokio::sync::broadcast;
use tokio_tungstenite::tungstenite::Message;
use tokio_tungstenite::WebSocketStream;

const MAX_TOPICS: usize = 40;
const SILENCE: Duration = Duration::from_secs(90);

struct Binding {
    id: u64,
    event: String,
    schema: String,
    table: String,
    filter: Option<String>,
}

struct Topic {
    name: String,
    join_ref: Value,
    bindings: Vec<Binding>,
}

#[derive(Default)]
pub struct Session {
    /// Format en tableaux (version 2) ou en objets (version 1), selon le client.
    arrays: bool,
    topics: Vec<Topic>,
    next_id: u64,
}

fn matches(binding: &Binding, change: &Value) -> bool {
    let kind = change["type"].as_str().unwrap_or("");
    if binding.event != "*" && !binding.event.eq_ignore_ascii_case(kind) {
        return false;
    }
    if binding.schema != "*" && binding.schema != change["schema"].as_str().unwrap_or("") {
        return false;
    }
    if binding.table != "*" && binding.table != change["table"].as_str().unwrap_or("") {
        return false;
    }
    let Some(filter) = &binding.filter else { return true };
    let row = if kind == "DELETE" { &change["old_record"] } else { &change["record"] };
    let Some((column, rest)) = filter.split_once('=') else { return false };
    let value = match &row[column] {
        Value::String(s) => s.clone(),
        Value::Null => return false,
        other => other.to_string(),
    };
    if let Some(wanted) = rest.strip_prefix("eq.") {
        return value == wanted;
    }
    // Un filtre non pris en charge ne laisse rien passer.
    rest.strip_prefix("in.(")
        .and_then(|r| r.strip_suffix(')'))
        .is_some_and(|list| list.split(',').any(|v| v.trim_matches('"') == value))
}

impl Session {
    fn frame(&self, join_ref: &Value, reference: &Value, topic: &str, event: &str, payload: Value) -> String {
        if self.arrays {
            json!([join_ref, reference, topic, event, payload]).to_string()
        } else {
            json!({"topic": topic, "event": event, "payload": payload, "ref": reference, "join_ref": join_ref})
                .to_string()
        }
    }

    pub fn receive(&mut self, text: &str) -> Vec<String> {
        let Ok(message) = serde_json::from_str::<Value>(text) else { return Vec::new() };
        let (join_ref, reference, topic, event, payload) = match &message {
            Value::Array(a) if a.len() == 5 => {
                self.arrays = true;
                (a[0].clone(), a[1].clone(), a[2].clone(), a[3].clone(), a[4].clone())
            }
            Value::Object(o) => {
                self.arrays = false;
                let get = |key: &str| o.get(key).cloned().unwrap_or(Value::Null);
                (get("join_ref"), get("ref"), get("topic"), get("event"), get("payload"))
            }
            _ => return Vec::new(),
        };
        let (Some(topic), Some(event)) = (topic.as_str(), event.as_str()) else { return Vec::new() };
        if topic.len() > 200 {
            return Vec::new();
        }
        let ok = |response: Value| json!({"status": "ok", "response": response});
        match event {
            "phx_join" => {
                self.topics.retain(|t| t.name != topic);
                if self.topics.len() >= MAX_TOPICS {
                    let refused = json!({"status": "error", "response": {"reason": "too many channels"}});
                    return vec![self.frame(&join_ref, &reference, topic, "phx_reply", refused)];
                }
                let asked = payload["config"]["postgres_changes"].as_array().cloned().unwrap_or_default();
                let mut bindings = Vec::new();
                let mut echoed = Vec::new();
                for mut wanted in asked.into_iter().take(40) {
                    if !wanted.is_object() {
                        continue;
                    }
                    self.next_id += 1;
                    let field = |v: &Value, key: &str, or: &str| v[key].as_str().unwrap_or(or).to_owned();
                    bindings.push(Binding {
                        id: self.next_id,
                        event: field(&wanted, "event", "*"),
                        schema: field(&wanted, "schema", "public"),
                        table: field(&wanted, "table", "*"),
                        filter: wanted["filter"].as_str().map(str::to_owned),
                    });
                    // Renvoyé tel quel : le client compare champ par champ.
                    wanted["id"] = json!(self.next_id);
                    echoed.push(wanted);
                }
                let listening = !bindings.is_empty();
                self.topics.push(Topic { name: topic.to_owned(), join_ref: join_ref.clone(), bindings });
                let response = if listening { json!({"postgres_changes": echoed}) } else { json!({}) };
                let mut out = vec![self.frame(&join_ref, &reference, topic, "phx_reply", ok(response))];
                if listening {
                    let ready = json!({
                        "status": "ok", "extension": "postgres_changes", "message": "Subscribed to PostgreSQL",
                        "channel": topic.strip_prefix("realtime:").unwrap_or(topic),
                    });
                    out.push(self.frame(&join_ref, &Value::Null, topic, "system", ready));
                }
                out
            }
            "phx_leave" => {
                self.topics.retain(|t| t.name != topic);
                vec![self.frame(&join_ref, &reference, topic, "phx_reply", ok(json!({})))]
            }
            "heartbeat" | "access_token" => {
                vec![self.frame(&join_ref, &reference, topic, "phx_reply", ok(json!({})))]
            }
            _ => Vec::new(),
        }
    }

    pub fn change(&self, change: &Value) -> Vec<String> {
        let mut out = Vec::new();
        for topic in &self.topics {
            let ids: Vec<u64> = topic.bindings.iter().filter(|b| matches(b, change)).map(|b| b.id).collect();
            if ids.is_empty() {
                continue;
            }
            let data = json!({
                "schema": change["schema"], "table": change["table"], "type": change["type"],
                "commit_timestamp": change["commit_timestamp"], "record": change["record"],
                "old_record": change["old_record"], "columns": [], "errors": Value::Null,
            });
            let payload = json!({"ids": ids, "data": data});
            out.push(self.frame(&topic.join_ref, &Value::Null, &topic.name, "postgres_changes", payload));
        }
        out
    }
}

pub async fn serve<S>(mut socket: WebSocketStream<S>, mut changes: broadcast::Receiver<Arc<Value>>)
where
    S: AsyncRead + AsyncWrite + Unpin,
{
    let mut session = Session::default();
    let silence = tokio::time::sleep(SILENCE);
    tokio::pin!(silence);
    loop {
        let replies = tokio::select! {
            incoming = socket.next() => match incoming {
                Some(Ok(message)) => {
                    silence.as_mut().reset(tokio::time::Instant::now() + SILENCE);
                    match message {
                        Message::Text(text) => session.receive(&text),
                        Message::Close(_) => break,
                        _ => Vec::new(),
                    }
                }
                _ => break,
            },
            change = changes.recv() => match change {
                Ok(change) => session.change(&change),
                // Client trop lent : il relira la base à sa reconnexion.
                Err(broadcast::error::RecvError::Lagged(_)) => break,
                Err(broadcast::error::RecvError::Closed) => break,
            },
            () = &mut silence => break,
        };
        for reply in replies {
            let sent = tokio::time::timeout(Duration::from_secs(15), socket.send(Message::Text(reply))).await;
            if !matches!(sent, Ok(Ok(()))) {
                return;
            }
        }
    }
    let _ = socket.close(None).await;
}

#[cfg(test)]
mod tests {
    use super::*;

    fn change(table: &str, kind: &str) -> Value {
        json!({"schema": "public", "table": table, "type": kind, "record": {"id": 1, "kind": "live_started"},
               "old_record": {}, "commit_timestamp": "2026-12-28T12:00:00Z"})
    }

    #[test]
    fn the_android_watcher_protocol() {
        let mut session = Session::default();
        let join = json!({"topic": "realtime:live", "event": "phx_join", "ref": "1", "join_ref": "1", "payload": {
            "config": {"postgres_changes": [{"event": "INSERT", "schema": "public", "table": "live_feed"}]}}});
        let replies = session.receive(&join.to_string());
        let reply: Value = serde_json::from_str(&replies[0]).unwrap();
        assert_eq!(reply["payload"]["response"]["postgres_changes"][0]["table"], "live_feed");
        assert_eq!(session.change(&change("live_feed", "INSERT")).len(), 1);
        assert!(session.change(&change("live_feed", "UPDATE")).is_empty());
        assert!(session.change(&change("sermons", "INSERT")).is_empty());
    }

    #[test]
    fn the_flutter_protocol_with_a_filter() {
        let mut session = Session::default();
        let join = json!(["3", "3", "realtime:x", "phx_join", {"config": {"postgres_changes": [
            {"event": "*", "schema": "public", "table": "studio_live", "filter": "id=eq.1"}]}}]);
        let replies = session.receive(&join.to_string());
        let reply: Value = serde_json::from_str(&replies[0]).unwrap();
        assert_eq!(reply[3], "phx_reply");
        assert_eq!(reply[4]["response"]["postgres_changes"][0]["filter"], "id=eq.1");
        let sent = session.change(&change("studio_live", "UPDATE"));
        let sent: Value = serde_json::from_str(&sent[0]).unwrap();
        assert_eq!(sent[3], "postgres_changes");
        assert_eq!(sent[4]["ids"][0], 1);
        session.receive(&json!(["3", "4", "realtime:x", "phx_leave", {}]).to_string());
        assert!(session.change(&change("studio_live", "UPDATE")).is_empty());
    }
}
