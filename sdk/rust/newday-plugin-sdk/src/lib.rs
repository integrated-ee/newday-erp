//! Rust WebAssembly partner plugin kit for New Day ERP (#35).
//!
//! Licensed under AGPL-3.0-only with New Day ERP's Section 7 additional permission (#683):
//! a WebAssembly plugin that interacts with New Day ERP only through this published plugin
//! interface (the WebAssembly contract, host functions, plugin kits and generated contract types)
//! may carry any licence.
//!
//! All money and decimal values cross the WebAssembly boundary as exact invariant strings
//! (never JSON binary floats). Use [`Decimal`] for exact arithmetic and rounding.

use extism_pdk::*;
use serde::{de::DeserializeOwned, Deserialize, Serialize};
use serde_json::Value;

#[host_fn]
extern "ExtismHost" {
    fn get_context() -> String;
    fn read_stream(request: String) -> String;
    fn read_stream_with_version(request: String) -> String;
    fn read_record_version(request: String) -> String;
    fn report_progress(value: i64);
}

/// Command context visible to plugins. Provenance is intentionally absent (design rule 7).
#[derive(Debug, Clone, Deserialize, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct PluginContext {
    pub tenant_id: String,
    pub company_id: String,
    pub actor: PluginActor,
    #[serde(default)]
    pub correlation_id: Option<String>,
}

/// Actor identity visible to plugins.
#[derive(Debug, Clone, Deserialize, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct PluginActor {
    pub id: String,
    pub kind: String,
}

/// Stream identifier matching New Day ERP's `StreamId`.
#[derive(Debug, Clone, Deserialize, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct StreamId {
    pub category: String,
    pub key: String,
}

impl StreamId {
    pub fn new(category: impl Into<String>, key: impl Into<String>) -> Self {
        Self {
            category: category.into(),
            key: key.into(),
        }
    }
}

/// Result of calling [`host_read_stream`] or [`host_read_record_version`].
#[derive(Debug, Clone, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct StreamSnapshot<T> {
    pub found: bool,
    pub state: Option<T>,
}

/// Result of calling [`host_read_stream_with_version`] (#640 parity).
#[derive(Debug, Clone, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct StreamVersionedSnapshot<T> {
    pub found: bool,
    pub version: i64,
    pub state: Option<T>,
}

/// Typed validation or contributor error returned by a plugin.
#[derive(Debug, Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct TypedError {
    pub code: String,
    pub message: String,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub field: Option<String>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub rule: Option<String>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub suggestion: Option<String>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub suggestion_reason: Option<String>,
}

impl TypedError {
    pub fn new(code: impl Into<String>, message: impl Into<String>) -> Self {
        Self {
            code: code.into(),
            message: message.into(),
            field: None,
            rule: None,
            suggestion: None,
            suggestion_reason: None,
        }
    }

    pub fn with_field(mut self, field: impl Into<String>) -> Self {
        self.field = Some(field.into());
        self
    }

    pub fn with_rule(mut self, rule: impl Into<String>) -> Self {
        self.rule = Some(rule.into());
        self
    }

    pub fn with_suggestion(mut self, command: impl Into<String>, reason: impl Into<String>) -> Self {
        self.suggestion = Some(command.into());
        self.suggestion_reason = Some(reason.into());
        self
    }
}

/// Envelope passed to a validator or defaulter export.
#[derive(Debug, Clone, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct CommandHookInput<T = Value> {
    pub command: String,
    pub input: T,
}

/// Output of a validator export.
#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct ValidationResponse {
    pub valid: bool,
    pub errors: Vec<TypedError>,
}

impl ValidationResponse {
    pub fn ok() -> Self {
        Self {
            valid: true,
            errors: Vec::new(),
        }
    }

    pub fn from_errors(errors: Vec<TypedError>) -> Self {
        Self {
            valid: errors.is_empty(),
            errors,
        }
    }
}

/// Envelope passed to a contributor export.
#[derive(Debug, Clone, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct ContributorHookInput<T = Value> {
    pub command: String,
    pub input: T,
    pub events: Vec<DecisionEvent>,
}

/// One event decided by the handler (visible to contributors).
#[derive(Debug, Clone, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct DecisionEvent {
    pub stream: StreamId,
    pub event_type: String,
    pub payload: Value,
}

/// One event contributed by a contributor hook.
#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct ContributedEvent {
    pub stream: StreamId,
    pub event_type: String,
    pub payload: Value,
}

/// Output of a contributor export.
#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct ContributionResponse {
    pub events: Vec<ContributedEvent>,
    pub errors: Vec<TypedError>,
}

impl ContributionResponse {
    pub fn none() -> Self {
        Self {
            events: Vec::new(),
            errors: Vec::new(),
        }
    }
}

/// Envelope passed to a provider or decision-rule provider export.
#[derive(Debug, Clone, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct ProviderHookInput<TReq = Value, TRes = Value> {
    pub slot: String,
    pub request: TReq,
    #[serde(default)]
    pub previous: Option<TRes>,
}

/// Envelope passed to a sync reactor export.
#[derive(Debug, Clone, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct ReactorHookInput<T = Value> {
    pub event_type: String,
    pub event: T,
}

/// One follow-up command returned by a sync reactor.
#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct FollowUpCommand {
    pub command: String,
    pub input: Value,
}

/// Output of a sync reactor export.
#[derive(Debug, Clone, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct ReactorResponse {
    pub commands: Vec<FollowUpCommand>,
}

#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
struct ReadStreamReq<'a> {
    category: &'a str,
    key: &'a str,
    #[serde(skip_serializing_if = "Option::is_none")]
    expected_type: Option<&'a str>,
}

#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
struct ReadRecordVersionReq<'a> {
    category: &'a str,
    key: &'a str,
    version: i64,
    #[serde(skip_serializing_if = "Option::is_none")]
    expected_type: Option<&'a str>,
}

/// Returns the current command context as raw JSON string.
pub fn host_get_context_raw() -> FnResult<String> {
    let raw = unsafe { get_context()? };
    Ok(raw)
}

/// Returns the current command context (never contains provenance).
pub fn host_get_context() -> FnResult<PluginContext> {
    let raw = host_get_context_raw()?;
    Ok(serde_json::from_str(&raw)?)
}

/// Reads a stream/record through `IReadContext.Get<TState>`, recording a `VersionRead`.
pub fn host_read_stream<T: DeserializeOwned>(category: &str, key: &str) -> FnResult<StreamSnapshot<T>> {
    let req = serde_json::to_string(&ReadStreamReq {
        category,
        key,
        expected_type: None,
    })?;
    let raw = unsafe { read_stream(req)? };
    Ok(serde_json::from_str(&raw)?)
}

/// Reads a stream/record and its version through `IReadContext.GetWithVersion<TState>`, recording a `VersionRead`.
pub fn host_read_stream_with_version<T: DeserializeOwned>(
    category: &str,
    key: &str,
    expected_type: Option<&str>,
) -> FnResult<StreamVersionedSnapshot<T>> {
    let req = serde_json::to_string(&ReadStreamReq {
        category,
        key,
        expected_type,
    })?;
    let raw = unsafe { read_stream_with_version(req)? };
    Ok(serde_json::from_str(&raw)?)
}

/// Reads an earlier version of a versioned record through `IReadContext.GetVersion<TState>`.
pub fn host_read_record_version<T: DeserializeOwned>(
    category: &str,
    key: &str,
    version: i64,
) -> FnResult<StreamSnapshot<T>> {
    let req = serde_json::to_string(&ReadRecordVersionReq {
        category,
        key,
        version,
        expected_type: None,
    })?;
    let raw = unsafe { read_record_version(req)? };
    Ok(serde_json::from_str(&raw)?)
}

/// Reports a diagnostic progress marker to the host (used for deterministic fuel tests).
pub fn host_report_progress(value: i64) -> FnResult<()> {
    unsafe { report_progress(value)? };
    Ok(())
}

/// Exact base-10 fixed-point decimal parsed from invariant strings (no `f64` precision loss).
#[derive(Debug, Clone, Copy)]
pub struct Decimal {
    /// Unscaled signed mantissa.
    pub mantissa: i128,
    /// Number of digits after the decimal point.
    pub scale: u32,
}

impl PartialEq for Decimal {
    fn eq(&self, other: &Self) -> bool {
        let a = self.normalize();
        let b = other.normalize();
        a.mantissa == b.mantissa && a.scale == b.scale
    }
}

impl Eq for Decimal {}

impl Decimal {
    /// Normalizes trailing fractional zeros so `100` equals `100.00`.
    pub fn normalize(mut self) -> Self {
        if self.mantissa == 0 {
            self.scale = 0;
            return self;
        }
        while self.scale > 0 && self.mantissa % 10 == 0 {
            self.mantissa /= 10;
            self.scale -= 1;
        }
        self
    }

    pub fn parse(s: &str) -> Result<Self, String> {
        let trimmed = s.trim();
        if trimmed.is_empty() {
            return Err("empty decimal string".into());
        }
        let (neg, rest) = if let Some(r) = trimmed.strip_prefix('-') {
            (true, r)
        } else if let Some(r) = trimmed.strip_prefix('+') {
            (false, r)
        } else {
            (false, trimmed)
        };
        let mut parts = rest.split('.');
        let int_part = parts.next().unwrap_or("");
        let frac_part = parts.next();
        if parts.next().is_some() {
            return Err(format!("multiple decimal points in '{s}'"));
        }
        let frac = frac_part.unwrap_or("");
        if int_part.is_empty() && frac.is_empty() {
            return Err(format!("invalid decimal '{s}'"));
        }
        if !int_part.bytes().all(|b| b.is_ascii_digit())
            || !frac.bytes().all(|b| b.is_ascii_digit())
        {
            return Err(format!("invalid decimal digits in '{s}'"));
        }
        let mut digits = String::with_capacity(int_part.len() + frac.len());
        digits.push_str(int_part);
        digits.push_str(frac);
        let mag: i128 = digits
            .parse()
            .map_err(|_| format!("decimal magnitude out of range in '{s}'"))?;
        let mantissa = if neg {
            mag.checked_neg().ok_or_else(|| format!("decimal overflow in '{s}'"))?
        } else {
            mag
        };
        Ok(Self {
            mantissa,
            scale: frac.len() as u32,
        })
    }

    /// Checked multiplication (returns `Err` on overflow instead of wrapping).
    pub fn checked_mul(self, rhs: Self) -> Result<Self, String> {
        let a = self.normalize();
        let b = rhs.normalize();
        let mantissa = a
            .mantissa
            .checked_mul(b.mantissa)
            .ok_or_else(|| "decimal multiplication overflow".to_string())?;
        let scale = a
            .scale
            .checked_add(b.scale)
            .ok_or_else(|| "decimal scale overflow".to_string())?;
        Ok(Self { mantissa, scale })
    }

    pub fn mul(self, rhs: Self) -> Self {
        self.checked_mul(rhs).expect("decimal multiplication overflow")
    }

    /// Rounds half away from zero to `target_scale` decimal places with checked arithmetic.
    pub fn checked_round_half_away(self, target_scale: u32) -> Result<Self, String> {
        if self.scale <= target_scale {
            let diff = target_scale - self.scale;
            let factor = 10_i128
                .checked_pow(diff)
                .ok_or_else(|| "decimal scale factor overflow".to_string())?;
            let mantissa = self
                .mantissa
                .checked_mul(factor)
                .ok_or_else(|| "decimal scaling overflow".to_string())?;
            return Ok(Self {
                mantissa,
                scale: target_scale,
            });
        }
        let drop = self.scale - target_scale;
        if drop > 38 {
            return Ok(Self {
                mantissa: 0,
                scale: target_scale,
            });
        }
        let divisor = 10_i128
            .checked_pow(drop)
            .ok_or_else(|| "decimal divisor overflow".to_string())?;
        let q = self.mantissa / divisor;
        let r = (self.mantissa % divisor).abs();
        let half = divisor / 2;
        let rounded = if r >= half {
            if self.mantissa < 0 {
                q.checked_sub(1).ok_or_else(|| "decimal rounding overflow".to_string())?
            } else {
                q.checked_add(1).ok_or_else(|| "decimal rounding overflow".to_string())?
            }
        } else {
            q
        };
        Ok(Self {
            mantissa: rounded,
            scale: target_scale,
        })
    }

    /// Rounds half away from zero to `target_scale` decimal places.
    pub fn round_half_away(self, target_scale: u32) -> Self {
        self.checked_round_half_away(target_scale)
            .expect("decimal rounding overflow")
    }

    pub fn to_canonical_string(self) -> String {
        let sign = if self.mantissa < 0 { "-" } else { "" };
        let abs = self.mantissa.unsigned_abs();
        if self.scale == 0 {
            return format!("{sign}{abs}");
        }
        let digits = abs.to_string();
        let scale = self.scale as usize;
        if digits.len() <= scale {
            let zeros = "0".repeat(scale - digits.len());
            format!("{sign}0.{zeros}{digits}")
        } else {
            let split = digits.len() - scale;
            format!("{sign}{}.{}", &digits[..split], &digits[split..])
        }
    }
}
