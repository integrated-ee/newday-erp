//! Rust WebAssembly partner plugin kit for New Day ERP (#35).
//!
//! Licensed under AGPL-3.0-only with New Day ERP's Section 7 additional permission (#683):
//! a WebAssembly plugin that interacts with New Day ERP only through this published plugin
//! interface (the WebAssembly contract, host functions, plugin kits and generated contract types)
//! may carry any licence.
//!
//! All money and decimal values cross the WebAssembly boundary as exact invariant strings
//! (never JSON binary floats). Use [`Decimal`] for exact arithmetic and rounding.

#[cfg(target_arch = "wasm32")]
use extism_pdk::*;
use serde::{de::DeserializeOwned, Deserialize, Serialize};
use serde_json::Value;

#[cfg(target_arch = "wasm32")]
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

    /// Alias for [`ValidationResponse::from_errors`] when returning one or more validation errors.
    pub fn fail(errors: Vec<TypedError>) -> Self {
        Self::from_errors(errors)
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

/// One event contributed by a contributor hook: one your package's manifest declares under `events`, in the package's own
/// stream `<id>.log`, under the key `{companyId}:<your key>` of the command's company. Any other refuses the command.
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

#[cfg(target_arch = "wasm32")]
#[derive(Serialize)]
#[serde(rename_all = "camelCase")]
struct ReadStreamReq<'a> {
    category: &'a str,
    key: &'a str,
    #[serde(skip_serializing_if = "Option::is_none")]
    expected_type: Option<&'a str>,
}

#[cfg(target_arch = "wasm32")]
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
#[cfg(target_arch = "wasm32")]
pub fn host_get_context_raw() -> FnResult<String> {
    let raw = unsafe { get_context()? };
    Ok(raw)
}

/// Returns the current command context (never contains provenance).
#[cfg(target_arch = "wasm32")]
pub fn host_get_context() -> FnResult<PluginContext> {
    let raw = host_get_context_raw()?;
    Ok(serde_json::from_str(&raw)?)
}

/// Reads a stream/record through `IReadContext.Get<TState>`, recording a `VersionRead`.
#[cfg(target_arch = "wasm32")]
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
#[cfg(target_arch = "wasm32")]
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
#[cfg(target_arch = "wasm32")]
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
#[cfg(target_arch = "wasm32")]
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

/// Host abstraction and in-memory mock host for local `cargo test` unit testing (#127).
///
/// Write plugin logic against [`PluginHost`]: production Wasm exports pass [`ExtismHost`], while
/// native Rust unit tests pass [`testing::MockHost`] with seeded streams and deterministic context.
pub trait PluginHost {
    fn context(&self) -> Result<PluginContext, String>;
    fn read_stream<T: DeserializeOwned>(
        &self,
        category: &str,
        key: &str,
        expected_type: Option<&str>,
    ) -> Result<StreamSnapshot<T>, String>;
    fn read_stream_with_version<T: DeserializeOwned>(
        &self,
        category: &str,
        key: &str,
        expected_type: Option<&str>,
    ) -> Result<StreamVersionedSnapshot<T>, String>;
    fn read_record_version<T: DeserializeOwned>(
        &self,
        category: &str,
        key: &str,
        version: i64,
        expected_type: Option<&str>,
    ) -> Result<StreamSnapshot<T>, String>;
}

/// Production [`PluginHost`] delegating to Extism host functions (Wasm target only).
#[cfg(target_arch = "wasm32")]
pub struct ExtismHost;

#[cfg(target_arch = "wasm32")]
impl PluginHost for ExtismHost {
    fn context(&self) -> Result<PluginContext, String> {
        host_get_context().map_err(|e| e.0.to_string())
    }

    fn read_stream<T: DeserializeOwned>(
        &self,
        category: &str,
        key: &str,
        _expected_type: Option<&str>,
    ) -> Result<StreamSnapshot<T>, String> {
        host_read_stream(category, key).map_err(|e| e.0.to_string())
    }

    fn read_stream_with_version<T: DeserializeOwned>(
        &self,
        category: &str,
        key: &str,
        expected_type: Option<&str>,
    ) -> Result<StreamVersionedSnapshot<T>, String> {
        host_read_stream_with_version(category, key, expected_type).map_err(|e| e.0.to_string())
    }

    fn read_record_version<T: DeserializeOwned>(
        &self,
        category: &str,
        key: &str,
        version: i64,
        _expected_type: Option<&str>,
    ) -> Result<StreamSnapshot<T>, String> {
        host_read_record_version(category, key, version).map_err(|e| e.0.to_string())
    }
}

/// Local unit-testing helpers runnable natively with `cargo test` (no ERP server or Wasm runtime required).
pub mod testing {
    use super::*;
    use std::collections::BTreeMap;

    /// In-memory mock implementation of [`PluginHost`] for partner unit tests.
    #[derive(Debug, Clone)]
    pub struct MockHost {
        ctx: PluginContext,
        streams: BTreeMap<(String, String), (i64, Value)>,
        record_versions: BTreeMap<(String, String, i64), Value>,
    }

    impl MockHost {
        /// Creates a mock host with fixed tenant/company/actor identifiers.
        pub fn new(company_id: impl Into<String>) -> Self {
            Self {
                ctx: PluginContext {
                    tenant_id: "00000000-0000-0000-0000-0000000000a1".into(),
                    company_id: company_id.into(),
                    actor: PluginActor {
                        id: "test-user".into(),
                        kind: "person".into(),
                    },
                    correlation_id: Some("00000000-0000-0000-0000-000000000001".into()),
                },
                streams: BTreeMap::new(),
                record_versions: BTreeMap::new(),
            }
        }

        /// Overrides the simulated [`PluginContext`].
        pub fn with_context(mut self, ctx: PluginContext) -> Self {
            self.ctx = ctx;
            self
        }

        /// Seeds a stream or versioned record state into the mock host.
        pub fn with_stream(
            mut self,
            category: impl Into<String>,
            key: impl Into<String>,
            version: i64,
            state: Value,
        ) -> Self {
            let cat = category.into();
            let k = key.into();
            self.record_versions.insert((cat.clone(), k.clone(), version), state.clone());
            self.streams.insert((cat, k), (version, state));
            self
        }

        /// Seeds a specific historical record version snapshot into the mock host.
        pub fn with_record_version(
            mut self,
            category: impl Into<String>,
            key: impl Into<String>,
            version: i64,
            state: Value,
        ) -> Self {
            self.record_versions
                .insert((category.into(), key.into(), version), state);
            self
        }
    }

    impl PluginHost for MockHost {
        fn context(&self) -> Result<PluginContext, String> {
            Ok(self.ctx.clone())
        }

        fn read_stream<T: DeserializeOwned>(
            &self,
            category: &str,
            key: &str,
            _expected_type: Option<&str>,
        ) -> Result<StreamSnapshot<T>, String> {
            match self.streams.get(&(category.to_string(), key.to_string())) {
                Some((_, val)) => {
                    let parsed = serde_json::from_value(val.clone()).map_err(|e| e.to_string())?;
                    Ok(StreamSnapshot {
                        found: true,
                        state: Some(parsed),
                    })
                }
                None => Ok(StreamSnapshot {
                    found: false,
                    state: None,
                }),
            }
        }

        fn read_stream_with_version<T: DeserializeOwned>(
            &self,
            category: &str,
            key: &str,
            _expected_type: Option<&str>,
        ) -> Result<StreamVersionedSnapshot<T>, String> {
            match self.streams.get(&(category.to_string(), key.to_string())) {
                Some((ver, val)) => {
                    let parsed = serde_json::from_value(val.clone()).map_err(|e| e.to_string())?;
                    Ok(StreamVersionedSnapshot {
                        found: true,
                        version: *ver,
                        state: Some(parsed),
                    })
                }
                None => Ok(StreamVersionedSnapshot {
                    found: false,
                    version: 0,
                    state: None,
                }),
            }
        }

        fn read_record_version<T: DeserializeOwned>(
            &self,
            category: &str,
            key: &str,
            version: i64,
            _expected_type: Option<&str>,
        ) -> Result<StreamSnapshot<T>, String> {
            match self
                .record_versions
                .get(&(category.to_string(), key.to_string(), version))
            {
                Some(val) => {
                    let parsed = serde_json::from_value(val.clone()).map_err(|e| e.to_string())?;
                    Ok(StreamSnapshot {
                        found: true,
                        state: Some(parsed),
                    })
                }
                None => Ok(StreamSnapshot {
                    found: false,
                    state: None,
                }),
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::testing::MockHost;
    use super::*;
    use serde_json::json;

    #[test]
    fn decimal_arithmetic_and_half_away_rounding() {
        let a = Decimal::parse("1.005").unwrap();
        assert_eq!(a.checked_round_half_away(2).unwrap().to_canonical_string(), "1.01");

        let neg = Decimal::parse("-1.005").unwrap();
        assert_eq!(neg.checked_round_half_away(2).unwrap().to_canonical_string(), "-1.01");

        let qty = Decimal::parse("3").unwrap();
        let price = Decimal::parse("19.99").unwrap();
        let line = qty.checked_mul(price).unwrap().checked_round_half_away(2).unwrap();
        assert_eq!(line, Decimal::parse("59.970").unwrap());
        assert_eq!(line.to_canonical_string(), "59.97");

        // Rejects non-ASCII digits and malformed text
        assert!(Decimal::parse("1,000.00").is_err());
        assert!(Decimal::parse("").is_err());
    }

    #[test]
    fn mock_host_supports_local_validator_unit_tests() {
        #[derive(Deserialize)]
        struct Account {
            balance: String,
        }

        let host = MockHost::new("00000000-0000-0000-0000-0000000000c1")
            .with_record_version("toy.account", "A1", 1, json!({ "balance": "100.00" }))
            .with_stream("toy.account", "A1", 3, json!({ "balance": "250.50" }));

        let ctx = host.context().unwrap();
        assert_eq!(ctx.company_id, "00000000-0000-0000-0000-0000000000c1");

        let snap = host
            .read_stream_with_version::<Account>("toy.account", "A1", None)
            .unwrap();
        assert!(snap.found);
        assert_eq!(snap.version, 3);
        assert_eq!(Decimal::parse(&snap.state.unwrap().balance).unwrap(), Decimal::parse("250.5").unwrap());

        let v1 = host
            .read_record_version::<Account>("toy.account", "A1", 1, None)
            .unwrap();
        assert!(v1.found);
        assert_eq!(v1.state.unwrap().balance, "100.00");

        let missing = host.read_stream::<Account>("toy.account", "NOPE", None).unwrap();
        assert!(!missing.found);

        let failed = ValidationResponse::fail(vec![TypedError::new("test.err", "bad")]);
        assert!(!failed.valid);
        assert_eq!(failed.errors.len(), 1);
    }
}
