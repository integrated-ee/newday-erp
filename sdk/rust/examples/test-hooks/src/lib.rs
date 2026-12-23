//! Comprehensive test Wasm plugin exercising every #35 scenario:
//! - sandbox limits (fresh instance counter, deterministic fuel loop, memory hog, trap, invalid JSON)
//! - host functions (`get_context`, `read_stream`, `read_stream_with_version`, `read_record_version`)
//! - all 5 synchronous hook kinds (validator enforcing/advisory, defaulter, contributor, provider/rule-provider, sync reactor)
//! - exact string decimal arithmetic (`1 * 1.005 -> 1.01`).

use std::sync::atomic::{AtomicI64, Ordering};

use extism_pdk::*;
use newday_plugin_sdk::{
    host_get_context_raw, host_read_record_version, host_read_stream,
    host_read_stream_with_version, host_report_progress, CommandHookInput, ContributedEvent,
    ContributionResponse, ContributorHookInput, Decimal, FollowUpCommand, ProviderHookInput,
    ReactorHookInput, ReactorResponse, StreamId, TypedError, ValidationResponse,
};
use serde::Deserialize;
use serde_json::{json, Value};

static COUNTER: AtomicI64 = AtomicI64::new(0);

// ---- 1. Sandbox / determinism / chaos exports ---------------------------------------------------

#[plugin_fn]
pub fn increment_counter(_input: String) -> FnResult<String> {
    let next = COUNTER.fetch_add(1, Ordering::SeqCst) + 1;
    Ok(json!({ "count": next }).to_string())
}

#[plugin_fn]
pub fn burn_fuel(input: String) -> FnResult<String> {
    let iterations: i64 = serde_json::from_str::<Value>(&input)
        .ok()
        .and_then(|v| v.get("iterations").and_then(|n| n.as_i64()))
        .unwrap_or(10_000_000);
    let mut acc: i64 = 0;
    for i in 1..=iterations {
        acc = acc.wrapping_add(i.wrapping_mul(31));
        if i % 1000 == 0 {
            host_report_progress(i)?;
        }
    }
    Ok(json!({ "acc": acc }).to_string())
}

#[plugin_fn]
pub fn allocate_memory(input: String) -> FnResult<String> {
    let megabytes: usize = serde_json::from_str::<Value>(&input)
        .ok()
        .and_then(|v| v.get("megabytes").and_then(|n| n.as_u64()))
        .unwrap_or(8) as usize;
    let mut buf: Vec<u8> = Vec::with_capacity(megabytes * 1024 * 1024);
    for i in 0..(megabytes * 1024 * 1024) {
        buf.push((i & 0xFF) as u8);
    }
    Ok(json!({ "bytes": buf.len() }).to_string())
}

#[plugin_fn]
pub fn trap_unreachable(_input: String) -> FnResult<String> {
    core::arch::wasm32::unreachable();
}

#[plugin_fn]
pub fn invalid_json_output(_input: String) -> FnResult<String> {
    Ok("not valid json {{{".to_string())
}

#[plugin_fn]
pub fn inconsistent_validation_output(_input: String) -> FnResult<String> {
    Ok(json!({ "valid": true, "errors": [{ "code": "x.bad", "message": "contradiction" }] }).to_string())
}

// ---- 2. Host read & context exports -------------------------------------------------------------

#[plugin_fn]
pub fn inspect_context(_input: String) -> FnResult<String> {
    host_get_context_raw()
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct ReadCallInput {
    category: String,
    key: String,
    #[serde(default)]
    expected_type: Option<String>,
    #[serde(default)]
    version: Option<i64>,
}

#[plugin_fn]
pub fn call_read_stream(input: String) -> FnResult<String> {
    let req: ReadCallInput = serde_json::from_str(&input)?;
    let snap = host_read_stream::<Value>(&req.category, &req.key)?;
    Ok(json!({ "found": snap.found, "state": snap.state }).to_string())
}

#[plugin_fn]
pub fn call_read_stream_with_version(input: String) -> FnResult<String> {
    let req: ReadCallInput = serde_json::from_str(&input)?;
    let snap = host_read_stream_with_version::<Value>(
        &req.category,
        &req.key,
        req.expected_type.as_deref(),
    )?;
    Ok(json!({ "found": snap.found, "version": snap.version, "state": snap.state }).to_string())
}

#[plugin_fn]
pub fn call_read_record_version(input: String) -> FnResult<String> {
    let req: ReadCallInput = serde_json::from_str(&input)?;
    let snap = host_read_record_version::<Value>(&req.category, &req.key, req.version.unwrap_or(1))?;
    Ok(json!({ "found": snap.found, "state": snap.state }).to_string())
}

// ---- 3. Hook exports for ToyModule / VersionToyModule / QuoteModule -----------------------------

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct DepositCmd {
    account_no: String,
    amount: String,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct ToyAccountState {
    #[allow(dead_code)]
    balance: String,
}

#[plugin_fn]
pub fn validate_deposit(input: String) -> FnResult<String> {
    let env: CommandHookInput<DepositCmd> = serde_json::from_str(&input)?;
    let mut errors = Vec::new();
    let amount = Decimal::parse(&env.input.amount).map_err(Error::msg)?;
    if amount.mantissa <= 0 {
        errors.push(
            TypedError::new("wasm-guard.amount-not-positive", "Deposit amount must be positive.")
                .with_field("amount")
                .with_rule("amount-positive"),
        );
    }

    let snap = host_read_stream::<ToyAccountState>("toy.account", &env.input.account_no)?;
    if !snap.found {
        errors.push(
            TypedError::new("wasm-guard.account-missing", "Account does not exist.")
                .with_field("accountNo")
                .with_rule("account-exists"),
        );
    }

    Ok(serde_json::to_string(&ValidationResponse::from_errors(errors))?)
}

#[plugin_fn]
pub fn validate_deposit_advisory(input: String) -> FnResult<String> {
    let env: CommandHookInput<DepositCmd> = serde_json::from_str(&input)?;
    let amount = Decimal::parse(&env.input.amount).map_err(Error::msg)?;
    let threshold = Decimal::parse("1000").map_err(Error::msg)?;
    let a = amount.round_half_away(2);
    let t = threshold.round_half_away(2);
    let mut errors = Vec::new();
    if a.mantissa >= t.mantissa {
        errors.push(
            TypedError::new("wasm-guard.large-deposit-warning", "Large deposit flagged for review.")
                .with_field("amount")
                .with_rule("large-deposit-advisory"),
        );
    }
    Ok(serde_json::to_string(&ValidationResponse::from_errors(errors))?)
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct ReadAccountVersionCmd {
    account_no: String,
    #[serde(default)]
    expected_version: Option<i64>,
}

/// Validator using `read_stream_with_version` to check stale expected versions (#640 parity).
#[plugin_fn]
pub fn validate_account_version(input: String) -> FnResult<String> {
    let env: CommandHookInput<ReadAccountVersionCmd> = serde_json::from_str(&input)?;
    let snap = host_read_stream_with_version::<Value>("toy.account", &env.input.account_no, None)?;
    let mut errors = Vec::new();
    if let Some(expected) = env.input.expected_version {
        if snap.version != expected {
            errors.push(
                TypedError::new(
                    "wasm-version.stale",
                    format!(
                        "Account {} is at version {}, not {}.",
                        env.input.account_no, snap.version, expected
                    ),
                )
                .with_field("expectedVersion")
                .with_rule("version-current"),
            );
        }
    }
    Ok(serde_json::to_string(&ValidationResponse::from_errors(errors))?)
}

/// Calls both `read_stream` and `read_stream_with_version` on the same account (WPH16: single VersionRead).
#[plugin_fn]
pub fn validate_read_both_ways(input: String) -> FnResult<String> {
    let env: CommandHookInput<ReadAccountVersionCmd> = serde_json::from_str(&input)?;
    let _ = host_read_stream::<Value>("toy.account", &env.input.account_no)?;
    let _ = host_read_stream_with_version::<Value>("toy.account", &env.input.account_no, None)?;
    Ok(serde_json::to_string(&ValidationResponse::ok())?)
}

/// Validator calling `read_stream_with_version` with a mismatched expectedType (WPH18).
#[plugin_fn]
pub fn validate_wrong_type(input: String) -> FnResult<String> {
    let env: CommandHookInput<ReadAccountVersionCmd> = serde_json::from_str(&input)?;
    let _ = host_read_stream_with_version::<Value>(
        "toy.account",
        &env.input.account_no,
        Some("VersionCard"),
    )?;
    Ok(serde_json::to_string(&ValidationResponse::ok())?)
}

/// Validator calling `read_stream` on an undeclared category (WPH20).
#[plugin_fn]
pub fn validate_forbidden_read(input: String) -> FnResult<String> {
    let _env: CommandHookInput<Value> = serde_json::from_str(&input)?;
    let _ = host_read_stream::<Value>("toy.settings", "default")?;
    Ok(serde_json::to_string(&ValidationResponse::ok())?)
}

/// Validator checking exact decimal multiplication (1 * 1.005 -> 1.01) via `newday-plugin-sdk::Decimal`.
#[plugin_fn]
pub fn validate_exact_decimal(input: String) -> FnResult<String> {
    let env: CommandHookInput<DepositCmd> = serde_json::from_str(&input)?;
    let unit = Decimal::parse(&env.input.amount).map_err(Error::msg)?;
    let rounded = unit.mul(Decimal::parse("1").unwrap()).round_half_away(2);
    if rounded.to_canonical_string() != "1.01" {
        return Ok(serde_json::to_string(&ValidationResponse::from_errors(vec![
            TypedError::new(
                "wasm-guard.rounding-failed",
                format!("Got {}", rounded.to_canonical_string()),
            )
            .with_field("amount"),
        ]))?);
    }
    Ok(serde_json::to_string(&ValidationResponse::ok())?)
}

/// Defaulter for `toy.open-account`: fills blank `name` with `"Wasm Account <accountNo>"`.
#[plugin_fn]
pub fn default_open_account(input: String) -> FnResult<String> {
    let env: CommandHookInput<Value> = serde_json::from_str(&input)?;
    let name = env
        .input
        .get("name")
        .and_then(|v| v.as_str())
        .unwrap_or("");
    if name.trim().is_empty() {
        let account_no = env
            .input
            .get("accountNo")
            .and_then(|v| v.as_str())
            .unwrap_or("");
        return Ok(json!({ "patch": { "name": format!("Wasm Account {account_no}") } }).to_string());
    }
    Ok(json!({ "patch": {} }).to_string())
}

/// Buggy defaulter that attempts to change `commandId` (WPH24 refusal).
#[plugin_fn]
pub fn default_change_command_id(_input: String) -> FnResult<String> {
    Ok(json!({ "patch": { "commandId": "11111111-1111-1111-1111-111111111111" } }).to_string())
}

/// Contributor on `toy.deposit` that adds another module's event, `toy-policy.large-deposit-flagged`, when amount >= 10000.
/// A package adds only events it declares itself, so the command is then refused (WPH43).
#[plugin_fn]
pub fn contribute_large_deposit(input: String) -> FnResult<String> {
    let env: ContributorHookInput<DepositCmd> = serde_json::from_str(&input)?;
    let amount = Decimal::parse(&env.input.amount).map_err(Error::msg)?.round_half_away(2);
    let threshold = Decimal::parse("10000").unwrap().round_half_away(2);
    let mut resp = ContributionResponse::none();
    if amount.mantissa >= threshold.mantissa {
        resp.events.push(ContributedEvent {
            stream: StreamId::new("toy-policy.flags", "all"),
            event_type: "toy-policy.large-deposit-flagged".to_string(),
            payload: json!({
                "accountNo": env.input.account_no,
                "amount": env.input.amount,
            }),
        });
    }
    Ok(serde_json::to_string(&resp)?)
}

/// Contributor returning a refusal error (WPH25).
#[plugin_fn]
pub fn contribute_refuse(_input: String) -> FnResult<String> {
    let resp = ContributionResponse {
        events: Vec::new(),
        errors: vec![TypedError::new("wasm-contrib.blocked", "Contribution refused by policy.").with_rule("contrib-allowed")],
    };
    Ok(serde_json::to_string(&resp)?)
}

/// Malformed contributor omitting `stream` and `payload` (Blocker 2 regression guard).
#[plugin_fn]
pub fn contribute_missing_stream(_input: String) -> FnResult<String> {
    Ok(json!({ "events": [{ "eventType": "toy.deposited", "payload": { "accountNo": "A1", "amount": "1" } }], "errors": [] }).to_string())
}

/// Malformed sync reactor omitting `input` (Blocker 2 regression guard).
#[plugin_fn]
pub fn react_missing_input(_input: String) -> FnResult<String> {
    Ok(json!({ "commands": [{ "command": "toy.deposit" }] }).to_string())
}

/// Exclusive provider for `quote.fee`: returns 2% of the requested amount as exact decimal string.
#[plugin_fn]
pub fn provide_exclusive_fee(input: String) -> FnResult<String> {
    let env: ProviderHookInput<String, String> = serde_json::from_str(&input)?;
    let amount = Decimal::parse(&env.request).map_err(Error::msg)?;
    let rate = Decimal::parse("0.02").unwrap();
    let fee = amount.mul(rate).round_half_away(2);
    Ok(json!({ "result": fee.to_canonical_string() }).to_string())
}

/// Chained provider for `quote.label`: appends `"+wasm"` to `previous`.
#[plugin_fn]
pub fn provide_chained_label(input: String) -> FnResult<String> {
    let env: ProviderHookInput<String, String> = serde_json::from_str(&input)?;
    let prev = env.previous.unwrap_or_default();
    Ok(json!({ "result": format!("{prev}+wasm") }).to_string())
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct RuleReq {
    amount: String,
}

/// Named decision rule provider returning a structured result record (`{ "fee": "...", "note": "wasm-rule" }`).
#[plugin_fn]
pub fn provide_decision_rule(input: String) -> FnResult<String> {
    let env: ProviderHookInput<RuleReq, Value> = serde_json::from_str(&input)?;
    let amount = Decimal::parse(&env.request.amount).map_err(Error::msg)?;
    let fee = amount.mul(Decimal::parse("0.05").unwrap()).round_half_away(2);
    Ok(json!({
        "result": {
            "fee": fee.to_canonical_string(),
            "note": "wasm-rule"
        }
    })
    .to_string())
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
struct AccountOpenedEvent {
    account_no: String,
}

/// Sync reactor on `toy.account-opened`: issues a deterministic `toy.deposit` of `25.00`.
#[plugin_fn]
pub fn react_account_opened(input: String) -> FnResult<String> {
    let env: ReactorHookInput<AccountOpenedEvent> = serde_json::from_str(&input)?;
    // Deterministic GUID derived from account_no (simple FNV-1a 128-bit for test plugin determinism).
    let mut h1: u64 = 0xcbf29ce484222325;
    let mut h2: u64 = 0x100000001b3;
    for b in env.event.account_no.as_bytes() {
        h1 ^= *b as u64;
        h1 = h1.wrapping_mul(0x100000001b3);
        h2 ^= (*b as u64).wrapping_add(7);
        h2 = h2.wrapping_mul(0xcbf29ce484222325);
    }
    let bytes: [u8; 16] = [
        (h1 >> 56) as u8, (h1 >> 48) as u8, (h1 >> 40) as u8, (h1 >> 32) as u8,
        (h1 >> 24) as u8, (h1 >> 16) as u8, (h1 >> 8) as u8, h1 as u8,
        (h2 >> 56) as u8, (h2 >> 48) as u8, (h2 >> 40) as u8, (h2 >> 32) as u8,
        (h2 >> 24) as u8, (h2 >> 16) as u8, (h2 >> 8) as u8, h2 as u8,
    ];
    let cmd_id = format!(
        "{:02x}{:02x}{:02x}{:02x}-{:02x}{:02x}-{:02x}{:02x}-{:02x}{:02x}-{:02x}{:02x}{:02x}{:02x}{:02x}{:02x}",
        bytes[0], bytes[1], bytes[2], bytes[3],
        bytes[4], bytes[5],
        (bytes[6] & 0x0f) | 0x50, bytes[7],
        (bytes[8] & 0x3f) | 0x80, bytes[9],
        bytes[10], bytes[11], bytes[12], bytes[13], bytes[14], bytes[15]
    );

    let resp = ReactorResponse {
        commands: vec![FollowUpCommand {
            command: "toy.deposit".to_string(),
            input: json!({
                "commandId": cmd_id,
                "accountNo": env.event.account_no,
                "amount": "25.00"
            }),
        }],
    };
    Ok(serde_json::to_string(&resp)?)
}
