use newday_plugin_sdk::{PluginHost, StreamId, TypedError};
use serde::{Deserialize, Serialize};
use serde_json::{json, Value};

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct CreateItemInput {
    id: String,
    title: String,
}

#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
struct PartnerRecordWrite {
    category: String,
    key: String,
    data: Value,
}

#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
struct PartnerEventEmit {
    stream: StreamId,
    event_type: String,
    schema_version: i32,
    payload: Value,
}

#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
struct PartnerDecision {
    records: Vec<PartnerRecordWrite>,
    events: Vec<PartnerEventEmit>,
    errors: Vec<TypedError>,
}

fn handle_create_item(host: &impl PluginHost, input: CreateItemInput) -> PartnerDecision {
    let ctx = match host.context() {
        Ok(c) => c,
        Err(e) => {
            return PartnerDecision {
                records: vec![],
                events: vec![],
                errors: vec![TypedError::new("partner.checklist.context", e)],
            }
        }
    };
    let key = format!("{}:{}", ctx.company_id, input.id);
    PartnerDecision {
        records: vec![PartnerRecordWrite {
            category: "partner.checklist.item".into(),
            key: key.clone(),
            data: json!({ "id": input.id, "title": input.title, "status": "open" }),
        }],
        events: vec![PartnerEventEmit {
            stream: StreamId::new("partner.checklist.log", key),
            event_type: "partner.checklist.item-created".into(),
            schema_version: 1,
            payload: json!({ "id": input.id, "title": input.title }),
        }],
        errors: vec![],
    }
}

#[cfg(target_arch = "wasm32")]
#[extism_pdk::plugin_fn]
pub fn create_item(raw: String) -> extism_pdk::FnResult<String> {
    let env: newday_plugin_sdk::CommandHookInput<CreateItemInput> = serde_json::from_str(&raw)?;
    Ok(serde_json::to_string(&handle_create_item(
        &newday_plugin_sdk::ExtismHost,
        env.input,
    ))?)
}

#[cfg(test)]
mod tests {
    use super::*;
    use newday_plugin_sdk::testing::MockHost;

    #[test]
    fn creates_company_scoped_record_and_event() {
        let host = MockHost::new("00000000-0000-0000-0000-0000000000c1");
        let decision = handle_create_item(
            &host,
            CreateItemInput {
                id: "CHK-1".into(),
                title: "Verify safety seal".into(),
            },
        );
        assert!(decision.errors.is_empty());
        assert_eq!(decision.records.len(), 1);
        assert_eq!(
            decision.records[0].key,
            "00000000-0000-0000-0000-0000000000c1:CHK-1"
        );
        assert_eq!(decision.events.len(), 1);
        assert_eq!(decision.events[0].event_type, "partner.checklist.item-created");
    }
}
