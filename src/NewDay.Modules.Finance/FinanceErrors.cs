using NewDay.Kernel;
namespace NewDay.Modules.Finance;

/// <summary>
/// The stable error codes of finance setup. Never rename or reuse a shipped code. Every error also
/// carries the offending field (JSON path, camelCase), the rule and, where one exists, the command
/// that fixes it.
/// </summary>
public static class FinanceErrors
{
    /// <summary>The command needs a company, but the company of the command context has not been created.</summary>
    [Text("en", "The company has not been created yet.")]
    [Text("et", "Ettevõtet pole veel loodud.")]
    [NextStep("en", "Create the company first.")]
    [NextStep("et", "Loo kõigepealt ettevõte.")]
    public const string CompanyNotFound = "company.not-found";

    /// <summary>A company with this id already exists.</summary>
    [Text("en", "A company with this id already exists.")]
    [Text("et", "Selle tunnusega ettevõte on juba olemas.")]
    public const string CompanyExists = "company.exists";

    /// <summary>The new company's id is empty.</summary>
    [Text("en", "The new company needs an id.")]
    [Text("et", "Uuel ettevõttel peab olema tunnus.")]
    public const string CompanyIdRequired = "company.id-required";

    /// <summary>The command runs in the context of another company than the one it creates.</summary>
    [Text("en", "The command runs for another company than the one it creates.")]
    [Text("et", "Käsk on antud teise ettevõtte nimel kui see, mida see loob.")]
    public const string CompanyContextMismatch = "company.context-mismatch";

    /// <summary>The command needs a company in its context, but runs tenant-wide.</summary>
    [Text("en", "Choose a company first.")]
    [Text("et", "Vali kõigepealt ettevõte.")]
    public const string CompanyContextRequired = "company.context-required";

    /// <summary>The fiscal year to open would leave days without a period between it and the years already open.</summary>
    [Text("en", "The fiscal year would leave days without a period between it and the years already open.")]
    [Text("et", "Majandusaasta jätaks enda ja juba avatud aastate vahele perioodita päevi.")]
    public const string CompanyFiscalYearGap = "company.fiscal-year-gap";

    /// <summary>A day of the fiscal year to open is already in an accounting period.</summary>
    [Text("en", "Part of this fiscal year is already in an accounting period.")]
    [Text("et", "Osa sellest majandusaastast on juba mõnes raamatupidamisperioodis.")]
    public const string CompanyFiscalYearOverlaps = "company.fiscal-year-overlaps";

    /// <summary>The company name is empty.</summary>
    [Text("en", "The company needs a name.")]
    [Text("et", "Ettevõttel peab olema nimi.")]
    public const string CompanyNameRequired = "company.name-required";

    /// <summary>The base currency is not three uppercase letters, or its decimals are outside 0–4.</summary>
    [Text("en", "The base currency must be three uppercase letters with 0–4 decimals.")]
    [Text("et", "Põhivaluuta kood peab koosnema kolmest suurtähest; komakohti 0–4.")]
    public const string CompanyCurrencyInvalid = "company.currency-invalid";

    /// <summary>The country is not an ISO 3166-1 code in upper case; arg <c>instead</c> is the code that is meant, when known (#903).</summary>
    [Text("en", "The country must be a two-letter code of ISO 3166, in uppercase.")]
    [Text("et", "Riik peab olema ISO 3166 kahetäheline kood suurtähtedega.")]
    [NextStep("en", "Enter the country's two-letter code[: {instead}].")]
    [NextStep("et", "Sisesta riigi kahetäheline kood[: {instead}].")]
    public const string CompanyCountryInvalid = "company.country-invalid";

    /// <summary>
    /// The country cannot be corrected: a country pack is applied (spec parties P75). Field <c>country</c>, rule
    /// <c>no-country-pack</c>, arg <c>packs</c>.
    /// </summary>
    [Text("en", "The country cannot be changed: the country pack {packs} has been applied to the company.")]
    [Text("et", "Riiki ei saa muuta: ettevõttele on rakendatud riigipakett {packs}.")]
    [NextStep("en", "Create a new company in the right country and archive this one.")]
    [NextStep("et", "Loo õige riigiga uus ettevõte ja arhiveeri see.")]
    public const string CompanyCountryPackApplied = "company.country-pack-applied";

    /// <summary>
    /// An agent or plugin tried to correct the country (spec parties P74), as with <c>company.set-details</c>. Rule
    /// <c>person-required</c>.
    /// </summary>
    [Text("en", "Only a person can change the company's country.")]
    [Text("et", "Ettevõtte riiki saab muuta ainult inimene.")]
    public const string CompanyCountryNeedsPerson = "company.country-needs-person";

    /// <summary>
    /// Warning of every <c>company.set-country</c> that changes the country (spec parties P76): an e-invoice takes the
    /// seller's country when it is built. Field <c>country</c>, rule <c>sent-e-invoices-stay</c>, arg <c>previousCountry</c>.
    /// </summary>
    [Text("en", "E-invoices already sent keep the country {previousCountry}; those made from now on, also for older invoices, get the new one.")]
    [Text("et", "Juba saadetud elektroonilistele arvetele jääb riik {previousCountry}; edaspidi koostatavad, ka varasemate arvete omad, saavad uue.")]
    [NextStep("en", "If an e-invoice channel is in use, check the company's address there.")]
    [NextStep("et", "Kui elektrooniliste arvete kanal on kasutusel, kontrolli seal ettevõtte aadressi.")]
    public const string SentEInvoicesKeepCountry = "company.sent-e-invoices-keep-country";

    /// <summary>The fiscal year does not start on the first day of a month, or (for a later year) not in the month the company's fiscal years start.</summary>
    [Text("en", "The fiscal year must start on the first day of the month the company's fiscal years start in.")]
    [Text("et", "Majandusaasta peab algama selle kuu esimesel päeval, millal ettevõtte majandusaastad algavad.")]
    public const string CompanyFiscalYearStartInvalid = "company.fiscal-year-start-invalid";

    /// <summary>The time zone is not an IANA time zone the runtime knows (spec company-time-zone Z5, Z10); rule <c>iana-time-zone</c>.</summary>
    [Text("en", "The time zone must be an IANA time zone, e.g. Europe/Berlin or UTC.")]
    [Text("et", "Ajavöönd peab olema IANA ajavöönd, nt Europe/Berlin või UTC.")]
    public const string CompanyTimeZoneInvalid = "company.time-zone-invalid";

    /// <summary>The company's new time zone is empty (spec company-time-zone Z10).</summary>
    [Text("en", "Enter the company's time zone, e.g. Europe/Berlin.")]
    [Text("et", "Sisesta ettevõtte ajavöönd, nt Europe/Berlin.")]
    public const string CompanyTimeZoneRequired = "company.time-zone-required";

    /// <summary>The command expected another version of the company than the current one (spec company-time-zone Z11); rule <c>version-current</c>.</summary>
    [Text("en", "The company was changed meanwhile. Open it again and repeat the change.")]
    [Text("et", "Ettevõtet on vahepeal muudetud. Ava see uuesti ja tee muudatus uuesti.")]
    public const string CompanyVersionConflict = "company.version-conflict";

    /// <summary>An account with this number already exists.</summary>
    [Text("en", "An account with this number already exists.")]
    [Text("et", "Selle numbriga konto on juba olemas.")]
    [NextStep("en", "Change the existing account instead.")]
    [NextStep("et", "Muuda hoopis olemasolevat kontot.")]
    public const string AccountDuplicate = "account.duplicate";

    /// <summary>The account number is empty or has characters other than A–Z, 0–9, '.', '-' and '_' (at most 20).</summary>
    [Text("en", "The account number may have only A–Z, 0–9, '.', '-' and '_' (at most 20).")]
    [Text("et", "Kontonumbris võivad olla ainult A–Z, 0–9, '.', '-' ja '_' (kuni 20).")]
    public const string AccountNoInvalid = "account.no-invalid";

    /// <summary>The account name is empty.</summary>
    [Text("en", "The account needs a name.")]
    [Text("et", "Kontol peab olema nimi.")]
    public const string AccountNameRequired = "account.name-required";

    /// <summary>The account category is not one of the defined categories.</summary>
    [Text("en", "The account category is not valid.")]
    [Text("et", "Konto kategooria ei sobi.")]
    public const string AccountCategoryInvalid = "account.category-invalid";

    /// <summary>The account does not exist. Args: <c>account</c> (when the command named one).</summary>
    [Text("en", "Account[ {account}] does not exist.")]
    [Text("et", "Kontot[ {account}] pole.")]
    [NextStep("en", "Create account[ {account}] first.")]
    [NextStep("et", "Loo kõigepealt konto[ {account}].")]
    public const string AccountNotFound = "account.not-found";

    /// <summary>The account is blocked for posting.</summary>
    [Text("en", "The account is blocked for posting.")]
    [Text("et", "Konto on kirjendamiseks blokeeritud.")]
    [NextStep("en", "Unblock the account, or choose another account.")]
    [NextStep("et", "Eemalda kontolt blokeering või vali teine konto.")]
    public const string AccountBlocked = "account.blocked";

    /// <summary>
    /// The account does not allow direct posting (e.g. a receivables or payables control account), so a
    /// document line or a manual journal may not name it; only posting rules post to it.
    /// </summary>
    [Text("en", "This account takes postings only from posting rules, not from document lines or manual journals.")]
    [Text("et", "Sellele kontole kirjendatakse ainult konteerimisreeglite kaudu, mitte dokumendiridadelt ega käsitsi kannetega.")]
    [NextStep("en", "Pick an account that allows direct posting, or allow direct posting on this account.")]
    [NextStep("et", "Vali konto, mis lubab otsekonteerimist, või luba sellel kontol otsekonteerimine.")]
    public const string AccountNoDirectPosting = "account.no-direct-posting";

    /// <summary>
    /// The account already has a use another setup holds (docs/specs/inventory.md, "Protected accounts"): turning direct
    /// posting back on for an account a use holds only its own postings on (field <c>directPosting</c>), or naming in a
    /// setup an account another module lists in <see cref="FinanceSlots.AccountUses"/>. Args: <c>account</c>, <c>use</c>
    /// (the existing use) and <c>owner</c> (the module that holds it).
    /// </summary>
    [Text("en", "Account {account} is already used as {use} by {owner}.")]
    [Text("et", "Konto {account} on juba kasutusel: {use} ({owner}).")]
    [NextStep("en", "Choose another account for this setup.")]
    [NextStep("et", "Vali selle seadistuse jaoks teine konto.")]
    public const string AccountInUse = "account.in-use";

    /// <summary>The command expected another version of the record than the current one.</summary>
    [Text("en", "The account was changed meanwhile. Open it again and repeat the change.")]
    [Text("et", "Kontot on vahepeal muudetud. Ava see uuesti ja tee muudatus uuesti.")]
    public const string AccountVersionConflict = "account.version-conflict";

    /// <summary>A cash account must be an asset account (spec home-key-figures HK3): marked on another category, or moved out of the assets while marked.</summary>
    [Text("en", "Only an asset account can be a cash account.")]
    [Text("et", "Rahakonto saab olla ainult varade konto.")]
    [NextStep("en", "Choose the asset category, or take the cash mark off.")]
    [NextStep("et", "Vali kategooriaks vara või eemalda rahakonto märge.")]
    public const string AccountCashNotAsset = "account.cash-not-asset";

    /// <summary>A dimension with this code already exists.</summary>
    [Text("en", "A dimension with this code already exists.")]
    [Text("et", "Selle koodiga dimensioon on juba olemas.")]
    public const string DimensionDuplicate = "dimension.duplicate";

    /// <summary>The dimension does not exist.</summary>
    [Text("en", "The dimension does not exist.")]
    [Text("et", "Sellist dimensiooni pole.")]
    [NextStep("en", "Create the dimension first.")]
    [NextStep("et", "Loo kõigepealt dimensioon.")]
    public const string DimensionNotFound = "dimension.not-found";

    /// <summary>A value with this code already exists in the dimension.</summary>
    [Text("en", "This dimension already has a value with this code.")]
    [Text("et", "Sellel dimensioonil on selle koodiga väärtus juba olemas.")]
    public const string DimensionValueDuplicate = "dimension.value-duplicate";

    /// <summary>The dimension value does not exist.</summary>
    [Text("en", "The dimension value does not exist.")]
    [Text("et", "Sellist dimensiooni väärtust pole.")]
    [NextStep("en", "Create the dimension value first.")]
    [NextStep("et", "Loo kõigepealt dimensiooni väärtus.")]
    public const string DimensionValueNotFound = "dimension.value-not-found";

    /// <summary>A dimension or value code is empty or malformed.</summary>
    [Text("en", "The code is empty or not valid.")]
    [Text("et", "Kood on tühi või ei sobi.")]
    public const string DimensionCodeInvalid = "dimension.code-invalid";

    /// <summary>A dimension or value name is empty.</summary>
    [Text("en", "A name is required.")]
    [Text("et", "Nimi on kohustuslik.")]
    public const string DimensionNameRequired = "dimension.name-required";

    /// <summary>The same dimension fills two global dimension slots.</summary>
    [Text("en", "The same dimension fills two global dimension slots.")]
    [Text("et", "Sama dimensioon on kahel globaalse dimensiooni kohal.")]
    public const string DimensionGlobalDuplicate = "dimension.global-duplicate";

    /// <summary>A dimension appears twice in one dimension set.</summary>
    [Text("en", "A dimension appears twice.")]
    [Text("et", "Dimensioon esineb kaks korda.")]
    public const string DimensionSetDuplicateDimension = "dimension.set-duplicate-dimension";

    /// <summary>Two different dimension sets hashed to the same id (practically never; reported rather than merged).</summary>
    [Text("en", "Two different dimension combinations got the same id. Report this to support.")]
    [Text("et", "Kaks erinevat dimensioonide kombinatsiooni said sama tunnuse. Teata sellest kasutajatoele.")]
    public const string DimensionSetCollision = "dimension.set-collision";

    /// <summary>A posting group with this code already exists.</summary>
    [Text("en", "A posting group with this code already exists.")]
    [Text("et", "Selle koodiga konteerimisgrupp on juba olemas.")]
    [NextStep("en", "Change the existing group instead.")]
    [NextStep("et", "Muuda hoopis olemasolevat gruppi.")]
    public const string PostingGroupDuplicate = "posting.group-duplicate";

    /// <summary>The posting group does not exist.</summary>
    [Text("en", "The posting group does not exist.")]
    [Text("et", "Sellist konteerimisgruppi pole.")]
    [NextStep("en", "Create the group first.")]
    [NextStep("et", "Loo kõigepealt grupp.")]
    public const string PostingGroupNotFound = "posting.group-not-found";

    /// <summary>A posting group or posting setup code is empty or malformed.</summary>
    [Text("en", "The code is empty or not valid.")]
    [Text("et", "Kood on tühi või ei sobi.")]
    public const string PostingCodeInvalid = "posting.code-invalid";

    /// <summary>A posting group description is empty.</summary>
    [Text("en", "The posting group needs a description.")]
    [Text("et", "Konteerimisgrupil peab olema kirjeldus.")]
    public const string PostingDescriptionRequired = "posting.description-required";

    /// <summary>A posting needs a posting group that does not exist.</summary>
    [Text("en", "The posting group this posting needs does not exist.")]
    [Text("et", "Konteerimisgruppi, mida see kirjendus vajab, pole.")]
    [NextStep("en", "Create the posting group with its account.")]
    [NextStep("et", "Loo konteerimisgrupp koos selle kontoga.")]
    public const string SetupMissingPostingGroup = "setup.missing-posting-group";

    /// <summary>A general posting setup row (business group × product group) is missing. Args: <c>businessGroup</c>, <c>productGroup</c>.</summary>
    [Text("en", "There is no general posting setup for business group {businessGroup} and product group {productGroup}.")]
    [Text("et", "Ärigrupi {businessGroup} ja tootegrupi {productGroup} üldine konteerimisseadistus puudub.")]
    [NextStep("en", "Set the general posting setup of business group {businessGroup} and product group {productGroup} with its accounts.")]
    [NextStep("et", "Määra ärigrupi {businessGroup} ja tootegrupi {productGroup} üldine konteerimisseadistus koos kontodega.")]
    public const string SetupMissingPostingSetup = "setup.missing-posting-setup";

    /// <summary>
    /// The setup exists, but the account a posting needs is not filled in. Args: <c>setup</c>, the code of the setup
    /// record (a posting group <c>DOMESTIC</c>, a general setup row <c>DOMESTIC × SERVICES</c>, a tax category
    /// <c>STANDARD</c>), when the setup is a record with a code.
    /// </summary>
    [Text("en", "The setup[ {setup}] has no account for this posting.")]
    [Text("et", "Seadistuses[ {setup}] puudub selle kirjenduse konto.")]
    [NextStep("en", "Fill in the missing account in the setup[ {setup}].")]
    [NextStep("et", "Täida seadistuses[ {setup}] puuduv konto.")]
    public const string SetupMissingAccount = "setup.missing-account";

    /// <summary>A tax category with this code already exists.</summary>
    [Text("en", "A tax category with this code already exists.")]
    [Text("et", "Selle koodiga maksukategooria on juba olemas.")]
    [NextStep("en", "Change the existing category, or add a rate to it.")]
    [NextStep("et", "Muuda olemasolevat kategooriat või lisa sellele määr.")]
    public const string TaxCategoryDuplicate = "tax.category-duplicate";

    /// <summary>The tax category does not exist.</summary>
    [Text("en", "The tax category does not exist.")]
    [Text("et", "Sellist maksukategooriat pole.")]
    [NextStep("en", "Create the tax category first.")]
    [NextStep("et", "Loo kõigepealt maksukategooria.")]
    public const string TaxCategoryNotFound = "tax.category-not-found";

    /// <summary>A tax category code is empty or malformed.</summary>
    [Text("en", "The tax category code is empty or not valid.")]
    [Text("et", "Maksukategooria kood on tühi või ei sobi.")]
    public const string TaxCodeInvalid = "tax.code-invalid";

    /// <summary>The tax treatment is not one of the defined treatments.</summary>
    [Text("en", "The tax treatment is not valid.")]
    [Text("et", "Maksustamise viis ei sobi.")]
    public const string TaxTreatmentInvalid = "tax.treatment-invalid";

    /// <summary>A tax category name is empty.</summary>
    [Text("en", "The tax category needs a name.")]
    [Text("et", "Maksukategoorial peab olema nimi.")]
    public const string TaxNameRequired = "tax.name-required";

    /// <summary>A tax rate is outside 0–100, has more than 4 decimals, or is not zero for a treatment that charges no tax.</summary>
    [Text("en", "The tax rate must be from 0 to 100 with at most 4 decimals, and 0 when no tax is charged.")]
    [Text("et", "Maksumäär peab olema 0–100, kuni 4 komakohaga, ja 0, kui maksu ei võeta.")]
    public const string TaxRateInvalid = "tax.rate-invalid";

    /// <summary>A rate table has two rates valid from the same date.</summary>
    [Text("en", "Two rates are valid from the same date.")]
    [Text("et", "Kaks määra kehtivad samast kuupäevast.")]
    public const string TaxRateDuplicateDate = "tax.rate-duplicate-date";

    /// <summary>A normal category needs at least one rate.</summary>
    [Text("en", "A normal tax category needs at least one rate.")]
    [Text("et", "Tavalisel maksukategoorial peab olema vähemalt üks määr.")]
    public const string TaxRateRequired = "tax.rate-required";

    /// <summary>No rate of the tax category is valid on the tax date.</summary>
    [Text("en", "The tax category has no rate valid on the tax date.")]
    [Text("et", "Maksukategoorial pole maksukuupäeval kehtivat määra.")]
    [NextStep("en", "Add a rate valid from the tax date or earlier.")]
    [NextStep("et", "Lisa määr, mis kehtib maksukuupäevast või varem.")]
    public const string TaxNoRate = "tax.no-rate";

    /// <summary>The tax point rule is malformed (e.g. a day of the following month outside 1–28).</summary>
    [Text("en", "The tax point rule is not valid.")]
    [Text("et", "Maksustamise hetke reegel ei sobi.")]
    public const string TaxPointInvalid = "tax.tax-point-invalid";

    /// <summary>A document line names no tax category and no product posting group to default it from (spec vat-from-item T4).</summary>
    [Text("en", "The line needs a tax category or a product posting group to take it from.")]
    [Text("et", "Real peab olema maksukategooria või toote konteerimisgrupp, millest see võtta.")]
    [NextStep("en", "Name the tax category on the line, or give the line a product posting group.")]
    [NextStep("et", "Märgi reale maksukategooria või toote konteerimisgrupp.")]
    public const string TaxCategoryRequired = "tax.category-required";

    /// <summary>A line names no tax category and its product posting group has no default category (spec vat-from-item T4).</summary>
    [Text("en", "The product posting group has no default tax category.")]
    [Text("et", "Toote konteerimisgrupil pole vaikimisi maksukategooriat.")]
    [NextStep("en", "Name the tax category on the line, or give the product posting group a default tax category.")]
    [NextStep("et", "Märgi maksukategooria reale või anna toote konteerimisgrupile vaikimisi maksukategooria.")]
    public const string TaxNoDefaultCategory = "tax.no-default-category";

    /// <summary>A defaulted line of a non-domestic party has no row in the treatment mapping (spec vat-from-item T4).</summary>
    [Text("en", "The party's VAT treatment has no tax category mapping for this line.")]
    [Text("et", "Osapoole käibemaksukohtlemisel pole selle rea jaoks maksukategooria vastavust.")]
    [NextStep("en", "Add the row to the VAT treatment mapping, or name the tax category on the line.")]
    [NextStep("et", "Lisa rida käibemaksukohtlemise vastavusse või märgi maksukategooria reale.")]
    public const string TaxNoTreatmentMapping = "tax.no-treatment-mapping";

    /// <summary>Two rows of a treatment mapping have the same direction, category and product group (spec vat-from-item T3).</summary>
    [Text("en", "Two rows of the mapping have the same direction, tax category and product group.")]
    [Text("et", "Vastavuse kahel real on sama suund, maksukategooria ja tootegrupp.")]
    public const string TaxMappingDuplicate = "tax.mapping-duplicate";

    /// <summary>
    /// A treatment mapping row's effective category does not fit its direction: a sales row to a self-assessed reverse-charge
    /// category, or a purchase row to a category without a deductible account (spec vat-from-item decision 13, T41).
    /// </summary>
    [Text("en", "The mapped tax category does not fit the direction of the row.")]
    [Text("et", "Vastavuses määratud maksukategooria ei sobi rea suunaga.")]
    [NextStep("en", "Map the row to another tax category, or set up the category's accounts first.")]
    [NextStep("et", "Määra reale teine maksukategooria või seadista enne kategooria kontod.")]
    public const string TaxMappingCategoryInvalid = "tax.mapping-category-invalid";

    /// <summary>
    /// A defaulted line would get a category outside the scope of tax for a party with neither a registration nor a VAT
    /// number, i.e. possibly a private person (spec vat-from-item decision 12, T38).
    /// </summary>
    [Text("en", "The default tax category is outside the scope of tax, which applies only to a business; this party has no registration or VAT number.")]
    [Text("et", "Vaikimisi maksukategooria on maksustamisväline, mis kehtib ainult ettevõttele; sellel osapoolel pole registrikoodi ega KMKR numbrit.")]
    [NextStep("en", "Name the tax category on the line, or add the party's registration or VAT number if it is a business.")]
    [NextStep("et", "Märgi maksukategooria reale või lisa osapoole registrikood või KMKR number, kui see on ettevõte.")]
    public const string TaxBusinessPartyRequired = "tax.business-party-required";

    /// <summary>A product group's default tax category is reverse charge or outside the scope (spec vat-from-item decision 14, T42).</summary>
    [Text("en", "A reverse-charge or outside-scope tax category cannot be a product group's default.")]
    [Text("et", "Pöördmaksustatav või maksustamisväline maksukategooria ei saa olla tootegrupi vaikimisi kategooria.")]
    [NextStep("en", "Default to the domestic tax category; the VAT treatment mapping picks the category for other parties.")]
    [NextStep("et", "Vali vaikimisi kodumaine maksukategooria; teiste osapoolte kategooria valib käibemaksukohtlemise vastavus.")]
    public const string PostingDefaultCategoryInvalid = "posting.default-category-invalid";

    /// <summary>No installed module supplies a setup pack with this code.</summary>
    [Text("en", "No installed module supplies this setup pack.")]
    [Text("et", "Ükski paigaldatud moodul ei paku seda seadistuspaketti.")]
    public const string SetupPackNotInstalled = "countrypack.not-installed";

    /// <summary>The pack is for another country than the company's.</summary>
    [Text("en", "The pack is for another country than the company's.")]
    [Text("et", "Pakett on mõeldud teise riigi jaoks kui ettevõtte oma.")]
    public const string SetupPackCountryMismatch = "countrypack.country-mismatch";

    /// <summary>The pack has more steps than fit in one plan; it must be split into packs applied one after another.</summary>
    [Text("en", "The pack is too large to apply at once.")]
    [Text("et", "Pakett on korraga rakendamiseks liiga suur.")]
    public const string SetupPackTooLarge = "countrypack.too-large";

    /// <summary>This or a newer version of the pack is already applied to the company.</summary>
    [Text("en", "This or a newer version of the pack is already applied.")]
    [Text("et", "See või uuem paketi versioon on juba rakendatud.")]
    public const string SetupPackAlreadyApplied = "countrypack.already-applied";

    /// <summary>A command of the automatic pack update ran for an actor that is not the system (spec auto-pack-updates section 2). Rule <c>system-actor</c>.</summary>
    [Text("en", "Only the system applies a pack's additions automatically.")]
    [Text("et", "Paketi lisandusi rakendab automaatselt ainult süsteem.")]
    [NextStep("en", "Apply the pack with Update pack instead.")]
    [NextStep("et", "Rakenda pakett nupuga Uuenda paketti.")]
    public const string SetupPackSystemOnly = "countrypack.system-only";

    /// <summary>A refusal of a pack's automatic additions names at least one reason (review m2 of #511). Field <c>reasons</c>, rule <c>reasons-required</c>.</summary>
    [Text("en", "Name at least one reason for the refusal.")]
    [Text("et", "Nimeta tagasilükkamiseks vähemalt üks põhjus.")]
    public const string SetupPackRefusalReasonsRequired = "countrypack.refusal-reasons-required";

    /// <summary>The notice of an automatic pack update is marked read by a person only (spec auto-pack-updates section 2). Rule <c>person-actor</c>.</summary>
    [Text("en", "Only a person can mark a pack update as read.")]
    [Text("et", "Paketi uuenduse saab loetuks märkida ainult inimene.")]
    public const string SetupPackPersonOnly = "countrypack.person-only";

    /// <summary>The automatic additions apply only to a pack the company already has (spec auto-pack-updates decision 7). Field <c>packCode</c>, rule <c>pack-applied</c>.</summary>
    [Text("en", "The pack was never applied to this company.")]
    [Text("et", "Seda paketti pole sellele ettevõttele kunagi rakendatud.")]
    [NextStep("en", "Apply the pack first.")]
    [NextStep("et", "Rakenda esmalt pakett.")]
    public const string SetupPackNotApplied = "countrypack.not-applied";

    /// <summary>The additions of the installed pack version were already applied (spec auto-pack-updates section 2). Rule <c>additions-version-newer</c>.</summary>
    [Text("en", "The additions of this pack version were already applied.")]
    [Text("et", "Selle paketiversiooni lisandused on juba rakendatud.")]
    public const string SetupPackAdditionsAlreadyApplied = "countrypack.additions-already-applied";

    /// <summary>No unread automatic update of the pack has this version (spec auto-pack-updates section 2). Field <c>version</c>, rule <c>update-matches</c>.</summary>
    [Text("en", "There is no unread automatic update of this pack version.")]
    [Text("et", "Selle paketiversiooni kohta pole lugemata automaatset uuendust.")]
    public const string SetupPackNoUpdateToAcknowledge = "countrypack.no-update-to-acknowledge";

    /// <summary>The automatic additions failed with an exception three times (spec auto-pack-updates section 6); the reason of the recorded refusal.</summary>
    [Text("en", "The automatic update failed.")]
    [Text("et", "Automaatne uuendus ebaõnnestus.")]
    [NextStep("en", "Update the pack by hand; its preview shows what it needs.")]
    [NextStep("et", "Uuenda paketti käsitsi; eelvaade näitab, mida see vajab.")]
    public const string SetupPackAdditionsFailed = "countrypack.additions-failed";

    /// <summary>A currency code is not three uppercase letters.</summary>
    [Text("en", "The currency code must be three uppercase letters.")]
    [Text("et", "Valuuta kood peab olema kolm suurtähte.")]
    public const string CurrencyCodeInvalid = "currency.code-invalid";

    /// <summary>A currency name is empty.</summary>
    [Text("en", "The currency needs a name.")]
    [Text("et", "Valuutal peab olema nimi.")]
    public const string CurrencyNameRequired = "currency.name-required";

    /// <summary>A currency's decimals are outside 0–4.</summary>
    [Text("en", "A currency has 0–4 decimals.")]
    [Text("et", "Valuutal on 0–4 komakohta.")]
    public const string CurrencyDecimalsInvalid = "currency.decimals-invalid";

    /// <summary>A currency with this code already exists.</summary>
    [Text("en", "A currency with this code already exists.")]
    [Text("et", "Selle koodiga valuuta on juba olemas.")]
    public const string CurrencyDuplicate = "currency.duplicate";

    /// <summary>The currency is the company's base currency, which needs no record and no rate.</summary>
    [Text("en", "This is the company's base currency; it needs no record and no rate.")]
    [Text("et", "See on ettevõtte põhivaluuta; see ei vaja kirjet ega kurssi.")]
    public const string CurrencyIsBase = "currency.is-base-currency";

    /// <summary>The currency has not been created. Args: <c>currency</c> (when the command named one).</summary>
    [Text("en", "Currency[ {currency}] has not been created.")]
    [Text("et", "Valuutat[ {currency}] pole loodud.")]
    [NextStep("en", "Create currency[ {currency}] and set its exchange rate.")]
    [NextStep("et", "Loo valuuta[ {currency}] ja määra selle vahetuskurss.")]
    public const string CurrencyNotFound = "currency.not-found";

    /// <summary>An exchange rate is not greater than zero or has more than 10 decimals.</summary>
    [Text("en", "An exchange rate must be greater than 0, with at most 10 decimals.")]
    [Text("et", "Vahetuskurss peab olema suurem kui 0, kuni 10 komakohaga.")]
    public const string CurrencyRateInvalid = "currency.rate-invalid";

    /// <summary>No exchange rate of the currency is valid on the date. Args: <c>currency</c>, <c>date</c>.</summary>
    [Text("en", "Currency {currency} has no exchange rate valid on {date:date}.")]
    [Text("et", "Valuutal {currency} pole kuupäeval {date:date} kehtivat vahetuskurssi.")]
    [NextStep("en", "Set an exchange rate of {currency} valid from {date:date} or earlier.")]
    [NextStep("et", "Määra valuutale {currency} vahetuskurss, mis kehtib kuupäevast {date:date} või varem.")]
    public const string CurrencyNoRate = "currency.no-rate";

    /// <summary>An import's base currency is not the company's base currency.</summary>
    [Text("en", "The import is for another base currency than the company's.")]
    [Text("et", "Import on teise põhivaluuta jaoks kui ettevõtte oma.")]
    public const string CurrencyImportBaseMismatch = "currency.import-base-mismatch";

    /// <summary>An import lists the same currency twice.</summary>
    [Text("en", "The import lists a currency twice.")]
    [Text("et", "Impordis on valuuta kaks korda.")]
    public const string CurrencyImportDuplicate = "currency.import-duplicate";

    /// <summary>An import has no rates.</summary>
    [Text("en", "The import has no rates.")]
    [Text("et", "Impordis pole kursse.")]
    public const string CurrencyImportEmpty = "currency.import-empty";

    /// <summary>A rate source code is not 1–20 letters (A–Z, a–z), digits and hyphens.</summary>
    [Text("en", "The rate source code may have 1–20 letters, digits and hyphens.")]
    [Text("et", "Kursiallika koodis võib olla 1–20 tähte, numbrit ja sidekriipsu.")]
    public const string CurrencySourceInvalid = "currency.source-invalid";

    /// <summary>The last rate is older than a day its source published on before the date (an import is missing). Suggests <c>currency.set-exchange-rate</c>.</summary>
    [Text("en", "The latest exchange rate is out of date; a rate import is missing.")]
    [Text("et", "Viimane vahetuskurss on aegunud; kursside import on puudu.")]
    [NextStep("en", "Import or set the missing exchange rate.")]
    [NextStep("et", "Impordi või määra puuduv vahetuskurss.")]
    public const string CurrencyRateOutdated = "currency.rate-outdated";

    /// <summary>No exchange rate source with this code is registered (scheduled import).</summary>
    [Text("en", "No exchange rate source with this code is set up.")]
    [Text("et", "Selle koodiga kursiallikat pole seadistatud.")]
    public const string CurrencySourceUnknown = "currency.source-unknown";

    /// <summary>The exchange rate source could not be read (network, feed format).</summary>
    [Text("en", "The exchange rate source could not be read. Try again later.")]
    [Text("et", "Kursiallikat ei õnnestunud lugeda. Proovi hiljem uuesti.")]
    public const string CurrencySourceUnavailable = "currency.source-unavailable";

    /// <summary>A calendar code is not 1–20 uppercase letters, digits, '.', '-' or '_' (spec services J2).</summary>
    [Text("en", "The calendar code must be 1–20 uppercase letters, digits, '.', '-' or '_'.")]
    [Text("et", "Kalendri kood peab olema 1–20 suurtähte, numbrit, '.', '-' või '_'.")]
    public const string CalendarCodeInvalid = "calendar.code-invalid";

    /// <summary>The company already has a calendar with this code. Suggests <c>calendar.update</c>.</summary>
    [Text("en", "A calendar with this code already exists.")]
    [Text("et", "Selle koodiga kalender on juba olemas.")]
    [NextStep("en", "Change the existing calendar instead.")]
    [NextStep("et", "Muuda hoopis olemasolevat kalendrit.")]
    public const string CalendarExists = "calendar.exists";

    /// <summary>A calendar needs a name.</summary>
    [Text("en", "The calendar needs a name.")]
    [Text("et", "Kalendril peab olema nimi.")]
    public const string CalendarNameRequired = "calendar.name-required";

    /// <summary>A calendar needs at least one working weekday, each once.</summary>
    [Text("en", "The calendar needs at least one working weekday, each named once.")]
    [Text("et", "Kalendris peab olema vähemalt üks tööpäev, igaüks üks kord.")]
    public const string CalendarWorkingDaysInvalid = "calendar.working-days-invalid";

    /// <summary>Hours per working day must be more than 0, at most 24, with at most 2 decimals.</summary>
    [Text("en", "Hours per working day must be more than 0 and at most 24, with at most 2 decimals.")]
    [Text("et", "Tunnid tööpäevas peavad olema suuremad kui 0 ja kuni 24, kuni 2 komakohaga.")]
    public const string CalendarHoursInvalid = "calendar.hours-invalid";

    /// <summary>No installed module answers the holiday set (slot <c>finance.public-holidays</c>).</summary>
    [Text("en", "No installed module knows this holiday set.")]
    [Text("et", "Ükski paigaldatud moodul ei tunne seda pühade komplekti.")]
    public const string CalendarHolidaySetUnknown = "calendar.holiday-set-unknown";

    /// <summary>The company has no calendar with this code. Suggests <c>calendar.create</c>.</summary>
    [Text("en", "The calendar does not exist.")]
    [Text("et", "Sellist kalendrit pole.")]
    [NextStep("en", "Create the calendar first.")]
    [NextStep("et", "Loo kõigepealt kalender.")]
    public const string CalendarNotFound = "calendar.not-found";

    /// <summary>The calendar changed since the version the caller looked at.</summary>
    [Text("en", "The calendar was changed meanwhile. Open it again and repeat the change.")]
    [Text("et", "Kalendrit on vahepeal muudetud. Ava see uuesti ja tee muudatus uuesti.")]
    public const string CalendarVersionConflict = "calendar.version-conflict";

    /// <summary>The company's legal name is empty (<c>company.set-details</c>).</summary>
    [Text("en", "The company needs a legal name.")]
    [Text("et", "Ettevõttel peab olema ärinimi.")]
    public const string CompanyLegalNameRequired = "company.legal-name-required";

    /// <summary>The registration number is not 1–35 letters, digits, spaces, '-', '.' or '/'.</summary>
    [Text("en", "The registration number may have only letters, digits, spaces, '-', '.' and '/' (at most 35).")]
    [Text("et", "Registrikoodis võivad olla ainult tähed, numbrid, tühikud, '-', '.' ja '/' (kuni 35).")]
    public const string CompanyRegistrationNumberInvalid = "company.registration-number-invalid";

    /// <summary>The VAT number is not two letters followed by 2–13 letters or digits (spaces ignored).</summary>
    [Text("en", "The VAT number must be a two-letter country prefix followed by 2–13 letters or digits.")]
    [Text("et", "KMKR number peab algama kahetähelise riigi eesliitega, millele järgneb 2–13 tähte või numbrit.")]
    public const string CompanyVatNumberInvalid = "company.vat-number-invalid";

    /// <summary>An address was given without a street.</summary>
    [Text("en", "The address needs a street.")]
    [Text("et", "Aadressil peab olema tänav.")]
    public const string CompanyAddressStreetRequired = "company.address-street-required";

    /// <summary>The e-mail address is not an address.</summary>
    [Text("en", "The e-mail address is not valid.")]
    [Text("et", "E-posti aadress ei sobi.")]
    public const string CompanyEmailInvalid = "company.email-invalid";

    /// <summary>A bank account to print is not a bank account of the company. Suggests <c>bank-account.create</c>.</summary>
    [Text("en", "The company has no bank account with this IBAN.")]
    [Text("et", "Ettevõttel pole selle IBAN-iga pangakontot.")]
    [NextStep("en", "Create the bank account first.")]
    [NextStep("et", "Loo kõigepealt pangakonto.")]
    public const string CompanyBankAccountNotFound = "company.bank-account-not-found";

    /// <summary>A bank account to print is blocked. Suggests <c>bank-account.update</c>.</summary>
    [Text("en", "The bank account is blocked.")]
    [Text("et", "Pangakonto on blokeeritud.")]
    [NextStep("en", "Unblock the bank account, or choose another one.")]
    [NextStep("et", "Eemalda pangakontolt blokeering või vali teine konto.")]
    public const string CompanyBankAccountBlocked = "company.bank-account-blocked";

    /// <summary>The same bank account is listed twice.</summary>
    [Text("en", "This bank account is already in the list.")]
    [Text("et", "See pangakonto on juba loetelus.")]
    public const string CompanyBankAccountDuplicate = "company.bank-account-duplicate";

    /// <summary>The company details changed since the version the caller looked at.</summary>
    [Text("en", "The company details were changed meanwhile. Open them again and repeat the change.")]
    [Text("et", "Ettevõtte andmeid on vahepeal muudetud. Ava need uuesti ja tee muudatus uuesti.")]
    public const string CompanyDetailsVersionConflict = "company.details-version-conflict";

    /// <summary>The kernel's generic <c>record.restore-version</c> was used on company details. Suggests <c>company.restore-details-version</c>.</summary>
    [Text("en", "Company details are set back with their own command.")]
    [Text("et", "Ettevõtte andmed taastatakse nende oma käsuga.")]
    [NextStep("en", "Restore the version with the company details command.")]
    [NextStep("et", "Taasta versioon ettevõtte andmete käsuga.")]
    public const string CompanyDetailsRestoreNotSupported = "company.details-restore-not-supported";

    /// <summary>
    /// An agent or plugin tried to change the company details: what documents print about the seller (VAT number, bank
    /// accounts) is changed only by people (spec seller-master-data decision 12). Rule <c>person-required</c>.
    /// </summary>
    [Text("en", "Only a person can change the company details.")]
    [Text("et", "Ettevõtte andmeid saab muuta ainult inimene.")]
    public const string CompanyDetailsNeedsPerson = "company.details-needs-person";
}
