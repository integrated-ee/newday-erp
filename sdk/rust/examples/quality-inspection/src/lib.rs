//! Sample full partner module in Rust (#552): Quality Inspection Protocol.
//!
//! Owns record category `quality.inspection`, commands `quality.create-inspection` and
//! `quality.complete-inspection`, and events `quality.inspection-created` and
//! `quality.inspection-completed`.

use extism_pdk::*;
use newday_plugin_sdk::{
    host_get_context, host_read_stream_with_version, CommandHookInput, Decimal, StreamId,
    TypedError,
};
use serde::{Deserialize, Serialize};
use serde_json::{json, Value};

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct CreateInspectionInput {
    id: String,
    item_code: String,
    lot_no: String,
    inspector: String,
    pass_threshold: Value,
    #[serde(default)]
    notes: Option<String>,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct CompleteInspectionInput {
    id: String,
    measured_score: Value,
    #[serde(default)]
    notes: Option<String>,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct StoredPartnerRecord {
    data: Value,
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

fn value_to_decimal(v: &Value) -> Result<Decimal, String> {
    match v {
        Value::String(s) => Decimal::parse(s),
        Value::Number(n) => Decimal::parse(&n.to_string()),
        _ => Err("expected numeric value".into()),
    }
}

fn refuse(err: TypedError) -> FnResult<String> {
    Ok(serde_json::to_string(&PartnerDecision {
        records: Vec::new(),
        events: Vec::new(),
        errors: vec![err],
    })?)
}

#[plugin_fn]
pub fn create_inspection(input: String) -> FnResult<String> {
    let env: CommandHookInput<CreateInspectionInput> = serde_json::from_str(&input)?;
    let ctx = host_get_context()?;
    let key = format!("{}:{}", ctx.company_id, env.input.id);

    let threshold = match value_to_decimal(&env.input.pass_threshold)
        .and_then(|d| d.checked_round_half_away(2))
    {
        Ok(d) => d,
        Err(_) => {
            return refuse(
                TypedError::new("quality.invalid-threshold", "Pass threshold must be a number.")
                    .with_field("passThreshold")
                    .with_rule("threshold-range"),
            );
        }
    };
    let zero = Decimal::parse("0.00").unwrap();
    let hundred = Decimal::parse("100.00").unwrap();
    if threshold.mantissa < zero.mantissa || threshold.mantissa > hundred.mantissa {
        return refuse(
            TypedError::new("quality.invalid-threshold", "Pass threshold must be between 0 and 100.")
                .with_field("passThreshold")
                .with_rule("threshold-range"),
        );
    }

    let existing = host_read_stream_with_version::<StoredPartnerRecord>("acme.quality.inspection", &key, None)?;
    if existing.found {
        return refuse(
            TypedError::new(
                "quality.already-exists",
                format!("Inspection '{}' already exists.", env.input.id),
            )
            .with_field("id")
            .with_rule("inspection-unique"),
        );
    }

    let record_data = json!({
        "id": env.input.id,
        "itemCode": env.input.item_code,
        "lotNo": env.input.lot_no,
        "inspector": env.input.inspector,
        "status": "draft",
        "passThreshold": threshold.to_canonical_string(),
        "measuredScore": Value::Null,
        "notes": env.input.notes,
    });

    let event_payload = json!({
        "id": env.input.id,
        "itemCode": env.input.item_code,
        "lotNo": env.input.lot_no,
    });

    Ok(serde_json::to_string(&PartnerDecision {
        records: vec![PartnerRecordWrite {
            category: "acme.quality.inspection".into(),
            key: key.clone(),
            data: record_data,
        }],
        events: vec![PartnerEventEmit {
            stream: StreamId::new("acme.quality.log", key),
            event_type: "acme.quality.inspection-created".into(),
            schema_version: 1,
            payload: event_payload,
        }],
        errors: Vec::new(),
    })?)
}

#[plugin_fn]
pub fn complete_inspection(input: String) -> FnResult<String> {
    let env: CommandHookInput<CompleteInspectionInput> = serde_json::from_str(&input)?;
    let ctx = host_get_context()?;
    let key = format!("{}:{}", ctx.company_id, env.input.id);

    let score = match value_to_decimal(&env.input.measured_score)
        .and_then(|d| d.checked_round_half_away(2))
    {
        Ok(d) => d,
        Err(_) => {
            return refuse(
                TypedError::new("quality.invalid-score", "Measured score must be a number.")
                    .with_field("measuredScore")
                    .with_rule("score-range"),
            );
        }
    };
    let zero = Decimal::parse("0.00").unwrap();
    let hundred = Decimal::parse("100.00").unwrap();
    if score.mantissa < zero.mantissa || score.mantissa > hundred.mantissa {
        return refuse(
            TypedError::new("quality.invalid-score", "Measured score must be between 0 and 100.")
                .with_field("measuredScore")
                .with_rule("score-range"),
        );
    }

    let snap = host_read_stream_with_version::<StoredPartnerRecord>("acme.quality.inspection", &key, None)?;
    let Some(stored) = snap.state else {
        return refuse(
            TypedError::new("quality.not-found", format!("Inspection '{}' was not found.", env.input.id))
                .with_field("id")
                .with_rule("inspection-exists"),
        );
    };

    let current_status = stored
        .data
        .get("status")
        .and_then(|v| v.as_str())
        .unwrap_or("");
    if current_status != "draft" {
        return refuse(
            TypedError::new(
                "quality.already-completed",
                format!("Inspection '{}' is already {}.", env.input.id, current_status),
            )
            .with_field("id")
            .with_rule("inspection-draft"),
        );
    }

    let threshold = stored
        .data
        .get("passThreshold")
        .and_then(|v| value_to_decimal(v).ok())
        .and_then(|d| d.checked_round_half_away(2).ok())
        .unwrap_or_else(|| Decimal::parse("80.00").unwrap());

    let next_status = if score.mantissa >= threshold.mantissa {
        "passed"
    } else {
        "failed"
    };

    let mut updated = stored.data.clone();
    if let Some(obj) = updated.as_object_mut() {
        obj.insert("status".into(), json!(next_status));
        obj.insert("measuredScore".into(), json!(score.to_canonical_string()));
        if let Some(notes) = env.input.notes {
            obj.insert("notes".into(), json!(notes));
        }
    }

    let event_payload = json!({
        "id": env.input.id,
        "status": next_status,
        "measuredScore": score.to_canonical_string(),
    });

    Ok(serde_json::to_string(&PartnerDecision {
        records: vec![PartnerRecordWrite {
            category: "acme.quality.inspection".into(),
            key: key.clone(),
            data: updated,
        }],
        events: vec![PartnerEventEmit {
            stream: StreamId::new("acme.quality.log", key),
            event_type: "acme.quality.inspection-completed".into(),
            schema_version: 1,
            payload: event_payload,
        }],
        errors: Vec::new(),
    })?)
}

/// Test export attempting to write into another module's category (`toy.settings`) — must be refused by PlanRunner.
#[plugin_fn]
pub fn illegal_write_other_category(_input: String) -> FnResult<String> {
    Ok(serde_json::to_string(&PartnerDecision {
        records: vec![PartnerRecordWrite {
            category: "toy.settings".into(),
            key: "default".into(),
            data: json!({ "fee": "999" }),
        }],
        events: Vec::new(),
        errors: Vec::new(),
    })?)
}

/// Sample cross-module validator export targeting `quality.create-inspection`: blocks lot `"BLOCKED-LOT"`.
#[plugin_fn]
pub fn validate_lot_not_blocked(input: String) -> FnResult<String> {
    let env: CommandHookInput<Value> = serde_json::from_str(&input)?;
    let lot = env.input.get("lotNo").and_then(|v| v.as_str()).unwrap_or("");
    let mut errors = Vec::new();
    if lot == "BLOCKED-LOT" {
        errors.push(
            TypedError::new("lot-guard.blocked", "Lot BLOCKED-LOT is quarantined.")
                .with_field("lotNo")
                .with_rule("lot-not-quarantined"),
        );
    }
    Ok(serde_json::to_string(&newday_plugin_sdk::ValidationResponse::from_errors(errors))?)
}
