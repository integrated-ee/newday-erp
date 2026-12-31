# What the e-invoicing module needs before a real operator (#84, #85, #339, #340)

## For Villem

Today New Day sends and receives e-invoices only through a stand-in on the same machine. This change prepares the
e-invoicing module for a real operator. It contains no operator's connection. When it is done:

1. **New Day keeps its own copy of the operator's list of receivers,** fetched once a night. If the operator sends an
   empty or half-empty list, the old copy stays.
2. **When the operator cannot be reached, invoices wait and nothing is lost.** New Day tries again with growing pauses for
   24 hours. One waiting invoice does not hold up the others. After 24 hours the invoice shows an error, and a person can
   send it again. Today a sent invoice gives up after about half a minute, and an automatic one disappears without a word.
3. **Receiving does not download the same invoices again and again,** and one broken invoice cannot stop the others.
   After five failed downloads it is set aside where you can see it. You can ask for it again, and the month's closing
   checklist reminds you of it.
4. **A company is connected to the operator, and disconnected, with a button.** Only a person can do it.
5. **"Sent" is a normal end** when the operator does not report delivery. New Day stops asking.
6. **A test server can never reach an operator's live service.** That needs a separate switch on the server.
7. **The Estonian e-invoice file follows the official format:** credit notes carry the bank account, long texts are cut,
   and wrong codes are refused before sending with a clear message. It also gains the small fields bc4est writes and ours
   did not, such as the row number and the bank's BIC.

What you should know:

- **A customer whose address is one line of text gets an e-invoice without the address in the file** (the PDF still has
  it), because the format demands the city separately. Fill in the customer's *City* to include it.
- **A customer with neither a country nor a VAT number needs the country filled in, once.** A registration number alone does
  not say whose it is: a Danish number can equal an Estonian company's, and the invoice would go to a stranger. When such
  a customer's number is in the operator's list, the invoice is not sent automatically. It shows why. Check who the customer
  is, and then you can send that one yourself; New Day warns you once more, and an agent cannot do it for you. **Count
  these customers before going live,** so that it does not come as a surprise.
- **A company you archive can still send for a day or two,** not only for seconds as question 2 of `company-archive.md` said
  first. An automatic send can wait up to 24 hours as a posting, until the receiver is checked, and then up to 24 hours again
  as a request, until the operator takes it. That happens only to invoices posted or sent before the archiving, and only when
  the operator could not be reached.
- **A receiver list that lost less than half of its numbers is accepted,** because New Day cannot tell a mistake from customers
  who left. A customer who is missing from it by mistake counts as no receiver: an invoice posted that day is not sent
  automatically, nothing on it says so, and it is not sent later by itself when the customer is back on the list. You can send
  it yourself.
- **A credit note can reach the customer before its invoice, or without it,** when the invoice is still waiting or was given
  up. Each document is sent on its own.

Nothing is sent to a real operator by this change, and nothing already posted changes.

## Status and scope

**Status.** Approved, 22 Dec 2026 (#803). **An amendment of the same day, also approved (#818), is at the end of this
page.** This page amends `docs/specs/slice-3/e-invoicing.md` (scenarios N…), whose notation and test data apply: company
"Demo OÜ" 12345678, customer C "Acme OÜ" 10000001, vendor V, SI-1, SC-1, D1, channel `fake`, format `test-json`.

**Built so far:** decision 30, E-ARVE-02 and the missing address of decision 25 (#842); decisions 1 to 14 with scenarios
ES1 to ES29u (#84), except what they say about mailboxes and connection requests, which comes with those.

**Decided by the orchestrator, 22 Dec 2026,** from the questions of the test author, and marked *(22 Dec)* where it
stands: how a channel's environment and the settings are checked at start (decisions 3, 6 and 8), what else is a failed
sync (6), that an archived company does not count (8), that an outage ends a round for its own channel only and that a
repeated delivery changes nothing in the row (11), what is kept of a cause (12), and what the start check with migration
off covers ("Existing data").

**Decided by the orchestrator, 22 Dec 2026, from the review of #899,** and marked *(review)* where it stands: scenarios ES29k to
ES29u, and decisions 2, 6, 11, 12 and 13.

**The points that review left open** were decided the same day and are marked *(open points)*: when a list that could not be
stored is read again (8), which other calls have a time limit and what a clock that was set back does (8 and 11), and that
nothing says which environment a request was meant for before its first try (11). Their scenarios ES29l2, ES29l3, ES29n1,
ES29p2, ES29q1, ES29q2, ES29s1, ES29s2 and ES29t2 to ES29t4 were written with the code, not before it.

**Depends on #503 in one part only.** `docs/specs/invoice-logo-and-address.md` increment A, as of its commit `0a88dfc7`,
defines `DocumentAddress` and gives the buyer's city and postal code. Decision 25 and scenarios ES70, ES71 and ES71a need
it. Everything else can be built and tested without it. Both specs change the line that chooses the buyer's country in the
e-invoice (decision 9a here, BA26 and BA26c there) to the same rule; whichever is merged second adapts to the first.

**Sources.** Our code (`main` at `bd3f9b52`), and the public e-arve 1.2 schema (`e-invoice_ver1.2.EN.xsd`, 28.08.2018).

**What the code does today** (read on 21 Dec 2026, before any of this was built):

- The send subscriber reads the log in order. An event that fails is delivered again after 2, 4, 8 and 16 seconds, and
  holds up every later event meanwhile. After 5 deliveries a send request is recorded as failed, and **an automatic send
  whose receiver check kept failing is dropped without a record** (`EInvoiceOutboundWorker.GiveUpAsync`).
- An automatic send is also dropped without a record when the server has no connection for the channel
  (`AutoSendAsync` answers `Ignored`).
- `EInvoiceBuilder.BuyerCountry` knows only the VAT number's prefix and the company's own country. The country on the
  customer is not used, although the posted snapshot has it.
- `IEInvoiceChannel.FetchAsync` returns every message with its content; the worker looks for known ids only afterwards.
- The poll lease lasts 5 minutes and is renewed only before a message is recorded, not before a call to the channel.
- `IsReceiverAsync` asks the channel at every automatic send, without the buyer's country. Nothing is stored.
- `QuestionsAsync` asks about every attempt that is `Sent`, with no time limit; a channel that never reports is asked forever.
- The file never says whether it is a test, and `Invoice/@invoiceId` is always the invoice number.
- Both the test and the live deployment run with `ASPNETCORE_ENVIRONMENT=Staging`, so the host environment's name
  cannot tell them apart.
- In Development the local operator is always on; `EInvoicing:UseLocalOperator=false` does not turn it off.
- `EArveFormat` writes `LegalAddress` without `City`, and a credit note without `PayToAccount` (#339). Since #842 (22 Dec
  2026) an address without a street or a city is left out, and a credit note has the seller's accounts.

## Decisions

The receive window, the number of attempts, the pauses and the half-size check are technical rules for talking to an
operator. No company would choose them differently, so they are not decision rules in the sense of ADR 0041 and get no
slot. The existing slots (VAT code, electronic address) stay as they are.

### Channels

1. **Optional abilities are separate interfaces.** A channel that has a receiver register, a mailbox to list, or an
   agreement to connect implements the interface for it. New members of `IEInvoiceChannel` have defaults. A channel
   written before this change works as before, through `FetchAsync` and `IsReceiverAsync`. The worker never calls
   `FetchAsync` on a channel with a mailbox, nor `IsReceiverAsync` on one with a register. `LocalOperatorChannel`
   implements onboarding only, so local development behaves as today.
2. **A channel says which environment it talks to:** `local` (default), `test` or `live`. The register copy and the
   mailbox are kept apart per environment.
   - **Received messages:** a message id from `test` is stored as `test:{id}`, so a test message can never hide a live one
     with the same id. Ids from `local` and `live` are stored as they are. Screens show the channel's own id and the
     environment beside it. *(22 Dec: this comes with the mailbox, in the next increment. Until then they show the stored
     id, so a test message reads `test:{id}`.)*
   - **Sent messages:** the message id is stored as the channel gives it. The attempt records the environment and shows it,
     so an invoice sent to a test service is never mistaken for a delivered one. *(22 Dec: `local` is recorded as well. An
     attempt from before this change has none.)*
   - **Delivery status** is asked only for attempts of the channel's own environment; an attempt that has none counts as
     `local` *(review)*. A message id means nothing in another environment, or belongs to another document there.
3. **The live guard is checked once, at start.** A `live` channel is allowed only when the server setting
   `EInvoicing:AllowLive` is `true`, and never when the host environment is Development or Testing. Otherwise the server
   does not start, and the error names the setting. A second check before every request was rejected: the environment and
   the addresses cannot change while the server runs. Two connections for one channel code also stop the start.
   **So does an environment other than these three,** whatever `EInvoicing:AllowLive` says, because a misspelt `live`
   would otherwise pass for a harmless one *(22 Dec)*. The check runs before any worker and before the web server.
4. **`EInvoicing:UseLocalOperator=false` turns the local operator off in Development too.** Left out, Development has it as
   today. Without this a developer's machine could never talk to an operator's test service.
5. **Operational rows are not business data.** The register copy, the mailbox bookkeeping and the waiting sends are tables
   in the host's schema `e_invoicing`, like `poll_lease` (slice-3 open question 37). Every business fact (sent, received,
   refused, set aside, connected) is an event written by a command. An event per register row was rejected: it would put
   a public list into the log every night. **What is lost if the tables are:** the register is fetched again. The mailbox
   is listed again for 30 days only, so an older message that was still pending would be missed. A waiting send would not
   be tried again until the send loop starts: then a request gets its row back (decision 11a). An automatic send that was not
   requested yet is missing. So a backup covers these tables too. While a version from before this change runs, waiting
   sends stand still; they are tried again when the newer version is back *(review)*.

### Receiver register

6. **Full copy, all or nothing.** One transaction replaces the copy. A sync fails, and changes nothing, when the
   channel is unreachable or refuses, when the list is empty (`e-invoice.register-empty`), or when the copy has at
   least 1,000 rows and the new list has fewer than half of them (`e-invoice.register-incomplete`). **Any other error
   while listing is a failed sync too** (`e-invoice.channel-rejected`): the old list stays, and the status names the type of
   the error *(22 Dec)*. The log has the type and the cleaned cause (decision 12), never the raw text *(review)*.
   **An entry too long to be a registration number, or one that cannot be stored,** is left out or fails the sync: either the
   copy is stored, or the sync is recorded as failed with its error. **A list that cannot be stored** is a failed sync as well,
   so the operator is not asked for it again in every cycle *(review)*.
   **As built** *(open points)*: an entry of more than 50 characters, the longest number a customer can have, is left out, and
   so is one with a NUL character, because its rest could be another company's number. A list that cannot be stored fails the
   sync with `e-invoice.register-not-stored`. So does a list of more than 2,000,000 entries: the whole list is held in memory
   while it is taken over, about 250 MB for that many. A country with a few hundred thousand companies is far below it.
   **A list that lost less than half is accepted.** The buyers missing from it are `NotAReceiver` until a later list has them:
   nothing is recorded on their invoices, and those are not sent afterwards by themselves *(review)*.
   **If the list really halved,** whoever runs the server sets `EInvoicing:SmallestRegister` to a number the new list
   reaches. A list with at least that many numbers is accepted whatever the old size was. The setting is then removed.
   An empty list is never accepted, also with the setting at 0. A value that is no whole number stops the start, and the
   error names the setting *(22 Dec)*.
7. **Only registration numbers are stored,** as the connector returns them, without spaces and each once. No names: a sole
   trader's name is personal data and nothing here needs it. A sole trader's registration number also points to a person,
   but it is a public code of a business and the check needs it. A connector must leave out numbers that can be personal
   identity codes. The copy is the operator's list, so it is stored once per server, without a tenant.
8. **Only the hosted poll cycle syncs, never the send worker.** A sync is due when a company uses the channel and
   - no sync has ever succeeded: at every poll cycle (every 10 minutes by default). After a list that could not be stored
     (decision 6) only 15 minutes after that try, because the fault is ours and the whole list would be read again
     *(open points)*;
   - otherwise: once a day at `EInvoicing:RegisterSyncAt` (UTC, default 00:30), and one hour after a failed sync.

   **A clock that was set back** does not put a sync off *(open points)*: a last success more than an hour ahead counts as none,
   and the time since a last try counts whichever way it lies.

   **An archived company does not count as using the channel,** for the reason it is not polled (CA42 of
   `company-archive.md`): an outside service is not asked on its behalf. A value of `EInvoicing:RegisterSyncAt` that is no
   time of day (`H:mm` or `H:mm:ss`) stops the start, and the error names the setting *(22 Dec)*.

   One instance syncs at a time. For the other, `AlreadyRunning` means there is nothing to do in this cycle.
9. **Automatic sending asks the copy,** in this order:
   - The connector says which number of a buyer its register would list (`NumberOf`), or null when it cannot reach that
     buyer at all, for example a buyer abroad. Null is `NotAReceiver`, also before the first sync.
   - If no sync has ever succeeded, the posting **waits** (decision 11). It is never recorded as "not a receiver".
   - A number that is not in the copy is `NotAReceiver`.
   - **On a channel with a register, a buyer whose country is unknown is never sent to automatically.** Unknown means
     neither a country of two capital letters in the posting's snapshot nor a VAT number with a prefix. The steps above
     are then made with the company's own country. If the number is in the copy, the posting gets
     `e-invoice.auto-send-refused` with `e-invoice.buyer-country-missing`. If not, it is `NotAReceiver`, so a private
     person's invoice shows no error.

   A person's `e-invoice.send` does not consult the copy, which can be a day old: the operator decides. A channel without a
   register is asked with `IsReceiverAsync` as today, with the buyer's country when it is known.

9a. **The buyer's country in the e-invoice** is the one in the posted snapshot when it is two capital letters, else today's
   rule: the VAT number's prefix, else the company's country. This holds for a hand send as well. Otherwise a person's
   *Send* to a Danish customer without a VAT number would name the customer as Estonian, and the operator would deliver
   to whoever has that number in Estonia. The rule for the electronic address (Peppol) does not change, as in #503.

   **When the country is unknown** (decision 9), `e-invoice.send` depends on who sends, whatever the channel. This is
   checked after every refusal that exists today, and a simulation says the same as the commit:
   - A person: accepted, with the warning `e-invoice.buyer-country-missing` (field `documentNo`, the same text).
   - An agent or a plugin: refused with `e-invoice.needs-person` (`documentNo`), because somebody has to check who the
     customer is.
   - The system actor: accepted without a warning. A channel without a register still sends automatically, as today.

### When the operator cannot be reached

10. **One policy for everything that is sent:** a send request, a connect or disconnect request, and an automatic send
    whose receiver check is not possible yet. "Unreachable" is `EInvoiceChannelUnavailableException`.
11. **The event waits in a table and the subscriber goes on.** After the first failure a row is written
    (`e_invoicing.send_wait`) and the log moves on, so one failure uses one delivery and blocks nothing.
    - The instance that holds the send subscriber's lease goes through the due rows once a minute, the longest due first,
      never at the same time as an event from the log. The pauses are 1, 2, 4, 8 and then 15 minutes.
    - The first unreachable answer ends that round for that channel and starts a pause of one minute without calls to it. An
      outage therefore costs one call a minute, not one per invoice. **The rows of other channels are tried in the same
      round as usual** *(22 Dec)*.
    - **The pause is checked last, just before the call:** after the marker, after "is this attempt still pending", and
      after the PDF. So an unmarked posting is ignored and a finished attempt is `AlreadyRecorded` also during an outage;
      neither gets a row. A new event that needs a call gets one. When a round reaches a row that needs a call during the
      pause, the round ends for that channel and the row is unchanged, unless it has waited 24 hours (decision 12).
    - **Any other failure in a round moves only its own row** to its next pause and counts towards that failure's limit
      (decision 13). The round goes on. A row that waits only for the first register copy is such a case, without a limit
      of its own.
    - Documents do not wait for each other. A credit note can reach the buyer before its waiting invoice, or without it.
    - The rows survive a restart. A crash between the row and the log's cursor delivers the event again. That is not a try of
      its own: the row keeps its first failure time, its number of failures, its next try and its cause *(22 Dec)*.
    - **A row keeps the environment it was made for** *(review)*. When the channel with that code now has another one, the row
      ends without any call, whether a round or the log comes to it: a request as `e-invoice.send-failed`, a posting as
      `e-invoice.auto-send-refused`, both with `e-invoice.channel-unavailable` and a text that names both environments. The
      checks before the call still come first (a finished attempt is `AlreadyRecorded`).
    - **A request says which environment it was asked in** *(22 Dec, #925)*: `e-invoice.send-requested` records the one the
      channel's module names (`EInvoiceChannelInfo.Environment`). The request goes by it from its first try on, so one of
      another environment ends as above, also when it was never tried. **A server does not start** when that environment and
      its connection's are not the same; the message names the channel and both.
      `infra/README.md` still asks that nothing is pending when a database moves: an automatic send that was not requested yet
      says no environment.
    - **Only the holder of the lease calls** *(review)*. When the connection that holds the subscriber's lease is cut, the
      worker makes no further call until it holds the lease again. It asks over that connection before every call and every
      round. A database that cannot be asked for the lease is asked again, at least once a minute *(open points)*. A machine
      or a network that fails closes no connection, so the worker has PostgreSQL end such a connection after about a minute
      *(open points)*. Otherwise the lease would stay taken for up to two hours, also for the worker that lost it.
    - **A call has a time limit** *(review)*, 3 minutes by default. A send or a receiver check that has not returned by then
      counts as unreachable, also when the connector ignores the cancellation. What it answers later is a lost answer.
      **Asking for a delivery status** has the same limit, and **reading the receiver list** one of 10 minutes *(open points)*.
      A status that does not come ends that company's refresh, as an unreachable channel does; the next one asks again.
    - **A lost answer** *(review)*: the operator took the document and we do not know. The same key is sent again and the
      operator says "already sent". The buyer gets one document.
    - **A clock that was set back** *(review)*: a row whose next try lies more than 15 minutes beyond the longest normal wait
      (15 minutes), so more than 30 minutes ahead, is due now. A channel's pause that began in the future, and a first failure
      that lies in the future, count from now *(open points)*.
11a. **A pending request without a row gets one again** *(22 Dec, #925)*, each time the send loop starts, that is when a server
    gets the lease. A row can be lost with its table, or was never written because an older version ran for a while.
    - **The row is as after a first failure now:** due at once, 24 hours from now, under the key of the request, so the operator
      can tell a repeat from a second invoice. When a try may have reached the channel, the 24 hours count from the request
      instead *(23 Dec, review of #1010)*: such a try came after it, so the row ends no later than one that was never lost, and
      nothing is sent after the channel may have forgotten the key. Its environment is the one the request was asked in, never the one the channel
      has at that moment. A row that is there stays as it is, so starting again does not start the 24 hours again.
    - **A request made more than 24 hours ago that a try may have reached the channel with** is not sent again by itself
      *(23 Dec, review of #971)*: it becomes `e-invoice.send-failed` with `e-invoice.channel-unavailable`, and the text says
      that it is not known whether the e-invoice arrived and that the operator or the buyer should be asked first. A person then
      sends it again with a reason (N29). One that no try can have reached gets its row at any age.
    - **An older request, which does not say its environment, is not sent by itself.** When it has no row either, it becomes
      `e-invoice.send-failed` with `e-invoice.channel-unavailable`. The text says that the environment was not recorded and that
      it is not known whether the e-invoice arrived. A person then sends it again with a reason (N29), after asking the operator
      or the buyer. The same holds when the log delivers such a request for the first time. One that has a row goes by the row.
    - **Only two requests are left out until the next start,** each logged once: one whose stream has no send request, and
      one whose stream holds an event of a module that is not installed *(23 Dec, review of #971)*. **A request that cannot be
      looked at for any other reason,** also one nobody foresaw, is looked for again after 1, 2, 4 and 8 minutes and then every
      15; its failure is logged the first time only *(23 Dec, review of #1010)*. The others get their rows. A listing that
      fails, of the tenants or of one tenant's requests, is logged the first time since that listing last worked, also when
      the search was unfinished already *(23 Dec, review of #1010)*.
    - **The log goes by the same 24 hours** *(#1061)* when it delivers a request again that has no row, because none could be written.
      When the content store fails and so cannot say whether a try may have reached the channel, that uses up the 5 tries of
      decision 13, and then counts as "may have".
    - An automatic send that was not requested yet and lost its row is not found: nothing tells it from a buyer who is not a
      receiver.
12. **After 24 hours, counted from the first failure, it is given up visibly.** This happens at a try that fails again,
    whatever the failure, unless it is one of the moment that is ours *(#1061)*: then the row stays and the log has
    an error each hour. **A round that ends because the channel is unreachable, or because of the pause,** also gives
    up every row of that channel that is due and has waited 24 hours, without a call. The checks before the call still come
    first, so a finished attempt is `AlreadyRecorded`. Otherwise new events that keep starting the pause could hold such a
    row for ever.
    - A send request: `e-invoice.send-failed` with `e-invoice.channel-unavailable`. The text keeps the last cause and says
      that **it is not known whether the e-invoice arrived**. Today's text "was not sent" is wrong after a timeout.
    - An automatic send: `e-invoice.auto-send-refused` with `e-invoice.receiver-check-unavailable`, so the document shows
      *Refused* with the reason. A person can send it without giving a reason (N35).
    - A connection request: `e-invoice.channel-connection-failed` with `e-invoice.channel-unavailable`.
    - **The code is the same whatever the last failure was,** for example a file that could not be made. The text names that
      last cause, so it stays visible *(22 Dec)*.
    - **What is kept of a cause** *(22 Dec)*: one line of at most 200 characters, without control characters, credentials,
      header values or anything of an address after its host and port. This holds for the waiting row, the register's status
      and the document. Of an error that no channel reported on purpose only the type is kept, because its message can hold
      anything. This is an exception to open question 30 of slice 3, which keeps the channel's words out of our messages:
      without the cause nobody could see why sending was given up.
    - **The operator's answers are treated the same way** *(review)*: the text, code, field and rule of a refusal and the detail
      of a delivery status. Of a message id only the control characters go, and it is cut at 200 characters; the rest of it
      stays as given, because the operator is asked with it.
    - **The log gets the cleaned cause too,** never the operator's or a library's raw text, also not inside an exception that is
      logged *(review)*.
    - **After an acceptance** *(review)* a failure to store it is never "could not be sent", whatever the number of tries and the
      time: the row stays, and the acceptance is recorded at a later try under the same key. The row itself says that the
      operator has answered, so this holds after a restart and while the operator is out for longer than a day. It holds for a
      refusal that could not be stored as well. Only the rounds try such a row: its failures have no limit, and a delivery from
      the log that fails without a limit would block the log *(open points)*.
    - **After the 24 hours the channel is called only when the database takes a row** *(#1061)*, which is tried right before the
      call. While nothing can be stored there is no call; then the one try that is left tells what became of the document. When
      the log delivers a request again whose row has waited 24 hours, the row is left to the rounds.
      One gap is left: a row can be stored and what became of the call can not, because the database fails in between or refuses
      it. Then the channel is called again at each pause until that is recorded (#1090), and it need not know the key any longer. The log has
      an error each hour meanwhile.
    - **Every text of a send that was given up after the channel was called** says that the document may have arrived
      *(review)*.
    - **A row whose event is not in the log** is removed after 24 hours with an Error in the log *(review)*. A log that cannot be
      read is another matter: the row stays.
13. **Other failures keep their limits:** 5 tries for an unexpected error, and for whatever the channel's call throws. A failure of
    the moment that is ours, such as a database that is away, is no try *(#1061)*, also not the last one after 24 hours. A PDF that is not there yet gets a row at its
    first delivery (decision 14a; it used to fail, #907; the 30 deliveries were dropped on 23 Dec, see the erratum). Outside a
    round the event is delivered again as today. What is given up is always visible:
    - An automatic send that used up its 5 tries becomes `e-invoice.auto-send-refused` with `e-invoice.channel-rejected`.
      Today it is dropped. An unmarked posting is never recorded.
    - **Any other refusal of an automatic `e-invoice.send`** is recorded as `e-invoice.auto-send-refused` with the refusal's own
      code *(review)*, for example one by another module's validator. Only `e-invoice.send-pending`,
      `e-invoice.reason-required` and `e-invoice.internal-correction-marked` record nothing.
    - **A server without a connection for the channel** records a send request as failed at once, as today, and a marked
      posting as `e-invoice.auto-send-refused` with `e-invoice.channel-unavailable`. Today the posting is dropped. The
      same happens to a waiting row when the server is started again without the connection.
    - **A marked posting whose format is no longer installed** becomes `e-invoice.auto-send-refused` with
      `e-invoice.format-unknown` *(22 Dec)*. Today it is dropped.
14. **How this differs from sending e-mail.** `EmailWorker` also waits 24 hours, but counts from the request and blocks its
    queue while the mail server cannot be reached. Counting from the first failure lets a server that was itself off for
    two days still send. Only its way of setting messages aside and going through them later is copied.
14a. **No e-invoice without its PDF** *(Villem, 22 Dec 2026, #907; the details below were decided with the tests)*. When the PDF could not be made, the send request waits like
    one whose channel cannot be reached: a row, the same pauses, 24 hours from the first failure. N28 of slice 3 used to send
    it without the PDF.
    - **Each try that finds the failure asks for the PDF again** (`documents.request-render`, by the worker), unless a request
      for it is open already. Waiting alone would help nobody, because the documents module tries a rendering only a few times.
      The last try, the one that gives up, asks for nothing.
    - **While the PDF is asked for and not there yet, the row waits on.** This uses up none of the tries of decision 13,
      and the row keeps why the PDF failed.
    - **It is no fault of the channel:** nothing is called, no pause starts, and a round goes on with the other rows.
    - **When the time is up:** `e-invoice.send-failed` with `e-invoice.pdf-required`. The text says that the e-invoice was
      **not sent**, and why the PDF could not be made. This is an exception to "the code is the same whatever the last
      failure was" (decision 12). It holds when the last failure is the PDF's; a row that got its PDF and then finds the
      channel unreachable ends as decision 12 says.
    - **A PDF that does not come at all** *(decided 22 Dec)*, for example because the renderer cannot be reached, counts as one
      that failed for the moment. The documents module records nothing then and goes on trying, so the worker asks for nothing:
      a second request would make a second version. Its first delivery gives the request a row, due at once, and the log goes
      on *(23 Dec, review of #971)*. The server looks for the PDF again after 2, 4, 8, 16 and 32 seconds and then every minute.
      Its 24 hours count from that delivery. The text says that the PDF was not made.
    - **A document that has a PDF is sent with it,** also when making a newer version failed.

### Receiving

15. **List, then download only what is new.** For a channel with a mailbox a poll lists from the window's start, stores
    what was offered, and downloads the messages that are not done. Those never tried come first, by date; then those
    tried longest ago. So messages that keep failing cannot stand in front of the others.
16. **The window** is computed from the stored offers, so there is no separate cursor to go wrong. No offers: now minus
    30 days. Otherwise: the earlier of the newest offer and the oldest pending offer, minus 1 day. "Pending" is not done
    and under 5 attempts.
    - **An offer's date is fixed when it is first stored: the date given, but never later than that moment.** Later listings
      do not change it. Cutting it only when it is read would let one invoice dated 2099 move the window along with the
      clock, and invoices offered in between would be missed.
    - An offer without a date neither moves nor holds the window. Where a day is needed (decision 19) it is the day the
      offer was first seen.
17. **What counts as an attempt, and when a poll stops.** The attempt is counted before the download. A refused, empty or
    unusable answer counts, and so does a failure to record the message.
    - **No connection** ends the poll, and that message's attempt is taken back.
    - **Two downloads in a row without an answer** (a timeout or a server error) always end the poll. One alone does not,
      because one invoice can be the cause.
    - The attempts of the unanswered downloads are taken back **only when nothing was answered in that poll.** If
      something was, the channel works and the messages are the cause, so they count.
    - They are taken back only during the first 24 hours after a message was first seen. Otherwise two broken messages
      alone in the mailbox would be tried for ever and never be set aside.
    - A poll that ended early shows as failed (decision 21). What it received before that stays. The next poll starts with
      the messages not tried yet (decision 15).
18. **After 5 attempts the message is set aside,** which is recorded as an event and listed under problems. It no longer
    holds the window. While the channel still lists it, it is tried **once a day**.
    - **Every poll begins by putting this right:** an offer that is not done, has 5 attempts and no set-aside event gets the
      event now. So a crash at the fifth failure loses nothing. If no error was stored, because the worker died during
      every download, the event has `e-invoice.message-not-available`.
    - `e-invoice.retry-message` (a person, with a reason) gives it 5 new attempts, also when it is no longer listed. The
      poll sets the attempts to 0 when a retry is requested **and** there are 5 attempts. After 5 more failures a second
      set-aside event is recorded; its command id contains the stream's version, so it is not taken for a repeat of the
      first. (A crash at exactly that fifth failure gives 5 more tries.)
    - **It is settled** when it is received, or when it turns out to be a file we already have. The first is known from the
      received e-invoice with the same id. The second leaves no such record, so `e-invoice.message-settled` is written.
      Then it leaves the problems and the closing warning.
    - A person cannot settle it by hand. It is only a warning, so it never prevents closing a period.
19. **A message set aside is a warning when the period is closed,** like a received invoice that is not posted. We do not
    know the invoice's own date, so the date is the offer's, in the company's time zone. *(22 Dec: since #864 the close
    reads only the received invoices that are open now, not all of the period. The messages set aside get such a set too:
    those that are neither received nor settled.)*
20. **A file that arrives but cannot be read is not a failed download.** It is recorded as `unreadable` as today (N43),
    and is done. So are duplicates.
21. **The last poll's failure is visible,** and is cleared by the next success. The existing shortest interval between two
    polls of a company is unchanged.
22. **The lease is renewed before the listing and before every download,** besides before recording as today. A lost
    lease ends the poll before the next call. A connector that must keep a pause between listings waits in
    `WaitToListAsync`, which the worker calls **before** it renews the lease, so the pause does not use up the time of the
    call. The pause and the time limit for one call must each stay well below the lease's 5 minutes.
23. **PDFs.** The PDF inside a received file is stored as the invoice's PDF when the channel delivered none. The first one
    counts. A PDF from the channel wins, but only when it starts with `%PDF-`; anything else is ignored and the invoice
    is received without it.

### Connecting a company

24. **Two commands with a reason, for a person only:** `e-invoice.connect-channel` and `e-invoice.disconnect-channel`.
    *(See the Amendment of 31 Dec 2026 at the end.)*
    They compensate each other. Each emits a request; the outbound worker calls the channel and records the answer. An
    agent is refused, because the command makes or ends an agreement in the company's name.
    - **A failure keeps the state as it was** and stores the error. One request at a time.
    - **Not a gate.** Sending and receiving do not require `connected`. An agreement may exist from before New Day, and
      the operator refuses by itself when it does not. For the same reason disconnecting an unconnected company is
      allowed.
    - **Connecting twice is allowed,** and the channel answers. A crash after the channel said yes but before we recorded
      it sends the request again. If the operator then refuses because the agreement exists, its text is shown and the
      company stays "not connected" here, while sending and receiving work.
    - **What is left for the person to do** outside New Day comes back as the channel's detail text and is shown, with the
      last day for it (`ConfirmBy`) when there is one. New Day does not learn when it was done. The channel page therefore
      shows whether the company itself is in the receiver register. It **warns** when the last day is over, the register was
      synced after it, and a company that is to receive is still not listed.

### Sending and the e-arve file (#339, #340)

25. **Address (needs #503).** `LegalAddress` is written only when both `PostalAddress1` and `City` are known. The buyer's
    come from #503 (its decision 10). The seller's come from the company's structured address, which the issue snapshot
    gains. Without a city the element is left out: the schema allows that, while an invented city would be false.
    Refusing would stop e-invoices to every customer with a one-line address.
26. **A channel without delivery status** says `ReportsStatus = false`. The attempt stays `sent`, is never asked about,
    takes no lease, and is not an error.
27. **The channel chooses the document's id** (`DocumentId`) before the file is written, and the format writes it where
    it has a place for one. For e-arve that is `Invoice/@invoiceId`; `InvoiceNumber` and `PaymentId` keep the invoice
    number. Without an id, or in a format without a place for it (Peppol), nothing changes. The id must depend only on the
    request, so a retry gives the same one. The stored file is what is sent again (N25), so a channel that needs the id
    reads it from the file.
28. **The file says whether it is a test:** `Header/Test` is `YES` for `test`, `NO` for `live`, and left out for `local`.
29. **"The operator already had it" is a warning on the document,** with the operator's own text. It normally follows a
    crash, but it can also mean that another system sent the same number, and then the customer never got this invoice.
30. **Account.** A credit note carries the seller's accounts in the model, like an invoice, so `PayToAccount` is always
    written. No account at all is refused (E-ARVE-02).
31. **Credit note quantities are negative,** like the amounts, so quantity × price = sum on every line. This changes N67.
    On reading, a credit note line's quantity takes the sign of its amount in the model, whatever the sender wrote.
32. **Codes that decide something are refused when wrong; texts are cut.** The rules are in the tables below.
33. **The fields bc4est writes and ours did not** are written where our data has them:

    | Element | Value |
    | --- | --- |
    | `Header/AppId` | `NewDay` |
    | `InvoiceInformation/PaymentReferenceNumber` | As `PaymentRefId`, under the same condition |
    | `InvoiceSumGroup/VAT/Currency` | The invoice's currency |
    | `ItemEntry/RowNo` | The line's position, from 1 |
    | `PaymentInfo/PaymentDescription` | `Arve {number}` or `Kreeditarve {number}`, never cut; today the number alone |
    | `PaymentInfo/PaymentTotalSum` of a credit note | The credit note's total, negative; today 0.00. `TotalToPay` stays 0.00 and `Payable` NO |
    | `PaymentInfo/PayToBIC` | The account's BIC, when known |

34. **The §15(4)1) reference only where it is true (#340).** The localization names the reason of its own category: the
    Estonian pack answers `KMS15-4-1` for `OUTSIDE-SCOPE` only. Any other outside-scope line is `TAX` 0% with
    `Reference/@extensionId` `VATEX-EU-O` and the category's own note as the text (the code itself when there is no
    note). Both are read back as category O. Refusing other outside-scope categories was rejected: deposits and
    damages are real cases.

| Rule | Refused when | Field |
| --- | --- | --- |
| E-ARVE-02 | No payment account | `invoice.paymentAccounts` |
| E-ARVE-03 | The buyer has no registration number, or one of spaces only (today its VAT number or nothing is written) | `invoice.buyer.registrationNumber` |
| E-ARVE-04 | A registration or VAT number is longer than 15 characters without spaces | `invoice.seller.…`, `invoice.buyer.…` |
| E-ARVE-05 | Without spaces and in capitals, the first account is not 2 letters + 2 digits + 1 to 30 letters or digits, or its BIC is not 8 or 11 characters in the ISO 9362 form | `invoice.paymentAccounts[0].iban`, `.bic` |
| E-ARVE-06 | The currency is not three capital letters A–Z | `invoice.currency` |
| E-ARVE-07 | The invoice number is longer than 100 characters, or the credited invoice's number longer than 20; *(review of #1033)* or the invoice number has a character that `PaymentDescription` does not take (outside U+0020 to U+00FF and Š š Ž ž) | `invoice.number`, `invoice.precedingInvoice.number` |

All are `e-invoice.business-rule` with the rule id. Every broken rule is reported, not only the first.

| Written as | Elements |
| --- | --- |
| Without spaces | registration and VAT numbers, also in `@regNumber` and `@sellerRegnumber`; accounts and BIC also in capitals |
| Cut to 100 characters | party names, `PayerName`, `PostalAddress1`, `City` |
| Cut to 70 characters | `PayToName` (amendment of 22 Dec 2026) |
| Cut to 10 / 500 | `PostalCode` / item `Description` and note text |
| Rounded to 4 decimals, half away from zero | `ItemAmount`, `ItemPrice` (`ItemSum` is not recomputed and is what counts, also when a tiny quantity becomes 0) |
| Left out | `PaymentRefId` unless it is 1 to 20 digits, spaces at the ends not counted or written; the PDF still shows the reference |

A cut never splits a surrogate pair: the character is left out whole. Only the file is cut; the model and the printed
invoice keep the full text *(22 Dec, #900: this holds for the address of either party)*. Accounts after the first that break E-ARVE-05 are left out of `AccountInfo`.

## Scenarios

"Register channel", "mailbox channel" and "onboarding channel" are test channels with the interface in question. Every
command scenario is also simulated: same events and errors, nothing written, the channel not called.

### 1. Environments and the live guard

| # | Given | When | Then |
| --- | --- | --- | --- |
| ES1 | A channel written before this change | Read its new members | Environment `local`, `ReportsStatus` true, `DocumentId` null; the scenarios N20–N48 are unchanged except N27, and N23, whose event now names the environment `local` |
| ES2 | `EInvoiceLiveGuard.Check` | (live, allowLive false, Staging); (live, true, Development); (live, true, Testing) | `InvalidOperationException` naming `EInvoicing:AllowLive`; the last two name the host environment |
| ES3 | The same | (live, true, Staging); (live, true, Production); (test or local, false, any) | No error |
| ES4 | A server with a `live` channel and no `EInvoicing:AllowLive` | Start | The start fails with ES2's error; no channel call was made |
| ES4a | A channel whose environment is `production`, `Live` or empty; `EInvoicing:AllowLive` true | Start | The start fails and names the channel, the environment and the three that exist; no worker runs and no channel call was made |
| ES5 | A server with two connections for code `fake` | Start | The start fails and names `fake` |
| ES6 | Message `7` received from a `test` channel; then the same channel is `live` and offers another invoice as `7` | Poll | Two inbound e-invoices, message ids `test:7` and `7` |
| ES7 | A `test` channel that answers with message id `abc` | Send SI-1; read `outbound-e-invoice` | Message id `abc`, without a prefix; the attempt has `environment` `test` |
| ES8 | Development with `EInvoicing:UseLocalOperator` left out; `true`; `false` | `ServerApp.UsesLocalOperator` | True; true; false. Outside Development as today |

### 2. Receiver register

| # | Given | When | Then |
| --- | --- | --- | --- |
| ES10 | A register channel listing " 1000 0001", "10000002", "10000001", "" | Sync | `Completed`; the copy holds 10000001 and 10000002 |
| ES11 | Copy {A, B}; the channel lists {B, C} | Sync | The copy is {B, C} |
| ES12 | Copy {A} | Sync while the channel is unreachable; refuses; lists nothing | `Failed` each time, with `e-invoice.channel-unavailable`, the channel's code, `e-invoice.register-empty`; the copy is still {A} and the last success is unchanged |
| ES12a | Copy {A, B} | Sync while listing throws any other error; times out inside the client; answers without a list | `Failed` each time with `e-invoice.channel-rejected` and the type of the error, nothing of its message; the copy and the last success are unchanged; tried again an hour later. A sync that is stopped with the server records nothing |
| ES13 | A copy of 1,000 | The channel lists 499; 500 | `Failed` `e-invoice.register-incomplete`, copy unchanged; `Completed` with 500 |
| ES13a | ES13 with 499, and `EInvoicing:SmallestRegister` 400; 500 | Sync | `Completed` with 499; `Failed` as before |
| ES13b | Copy {A, B}; `EInvoicing:SmallestRegister` 0; 1 | The channel lists nothing; only blanks | `Failed` with `e-invoice.register-empty`, copy unchanged |
| ES14 | A copy of 999 | The channel lists 1 | `Completed` with 1 |
| ES15 | Never synced; a company set up with the channel; then no company, or only an archived one | The hosted poll cycle | Synced; not synced |
| ES16 | Last success today 00:31 UTC | Cycle at 23:00; tomorrow 00:29; tomorrow 00:30 | Not due; not due; synced |
| ES16a | `EInvoicing:RegisterSyncAt` "25:00", "noon" or "7"; `EInvoicing:SmallestRegister` "many", "-1" or "1.5" | Start | The start fails and names the setting and the value. Left out or empty, it starts with the default |
| ES17 | A success yesterday and a failed sync at 00:30; never synced and a failed sync at 00:30 | Cycle at 00:40; 01:29; 01:30 | Not due, not due, tried again; due at every cycle |
| ES18 | Two instances | Both sync at once (PostgreSQL) | The channel is called once; the other gets `AlreadyRunning`, does nothing and records no failure |
| ES19 | Auto-send; C in the copy, B not | Post to each | C: requested and sent; B: `NotAReceiver`, nothing recorded. The channel's `IsReceiverAsync` is never called |
| ES19a | The register reaches buyers in EE only (`NumberOf`); 10000001 is in the copy; a customer in DK with number 10000001; one with an 11-digit number in LV; one in EE with "1000 0001" | Post to each, auto-send on | `NotAReceiver`; `NotAReceiver`; sent |
| ES19b | ES19a's DK customer with a DK VAT number and no country | Post | `NotAReceiver` (country from the VAT number) |
| ES19c | A customer with number 10000001, no country and no VAT number; the same with a number that is not in the copy; a private person without a number | Post to each, auto-send on | `e-invoice.auto-send-refused` with `e-invoice.buyer-country-missing`, the document is *Refused* with the text of that code, the channel is not called; `NotAReceiver`; `NotAReceiver` |
| ES19d | ES19c's first invoice; then the customer's country is set to EE and a second invoice posted | A person sends the first; the worker gets the second | Requested without a reason, with the warning of ES21b, because the posted snapshot has no country; sent; the second is sent automatically |
| ES21 | B not in the copy | A person sends an invoice to B | The channel is called and its answer recorded (N26) |
| ES21a | A customer with an address, country "DK", no VAT number, number 10000001; the same without a country; an old snapshot whose country is "Taani" | A person: `e-invoice.send` | The event's `invoice.buyer.address.countryCode` is DK; EE; EE. The last two have the warning of ES21b, the first has none |
| ES21b | SI-1 to a customer with number 10000001, no country and no VAT number; the same customer with a VAT number with a prefix; with a country | A person: simulate `e-invoice.send`; commit it; commit it again with the same command id | Accepted each time with the warning `e-invoice.buyer-country-missing` (`documentNo`), and the request is sent; for the other two customers no warning |
| ES21c | ES21b's three customers | An agent: simulate and commit `e-invoice.send` | `e-invoice.needs-person` (`documentNo`) both times and nothing recorded; accepted as today for the other two |
| ES21d | ES21b's first customer; a channel **without** a register whose `IsReceiverAsync` says yes; auto-send on | Post; the worker gets the posting | Requested by the system actor without a warning, and sent |

### 3. When the operator cannot be reached

"Round" is `EInvoiceDeliveries.RetryDueAsync`. The clock is moved by hand. T is the first failure.

| # | Given | When | Then |
| --- | --- | --- | --- |
| ES20 | Auto-send, never synced; SI-1 posted to C | The subscriber gets the posting | `Waiting`; no call to the channel; nothing recorded; the subscriber goes on to the next event |
| ES20a | Never synced; a posting to ES19a's DK customer | The subscriber gets it | `NotAReceiver` at once; no row |
| ES22 | ES20; the first sync is running on another instance; it completes at T + 3 h | Rounds from T + 1 min to T + 3 h 15 min | More than 5 tries, each `Waiting`; then `Requested` with `AutoSendCommandId`, and sent. SI-1 is sent once |
| ES23 | ES20; the register never comes | Rounds up to T + 23 h 59 min; the first try from T + 24 h | Waiting; `e-invoice.auto-send-refused` with `e-invoice.receiver-check-unavailable` naming the last sync error; the document is *Refused*; the row is gone. Sending by hand needs no reason |
| ES24 | ES23, but a person sent SI-1 at T + 2 h (by hand, attempt 1) | T + 24 h | `AlreadyRecorded`; no refusal |
| ES25 | SI-1 and SI-2 requested; the channel is unreachable for SI-1 only | The subscriber gets both | SI-1 `Waiting`, attempt 1 still `requested`; SI-2 is not called for up to 1 minute after the failure (`Waiting`), then sent in a round while SI-1 waits on |
| ES26 | The channel is unreachable; 100 requests | The subscriber gets them all; then 10 minutes of rounds | At most 1 call a minute; the subscriber's cursor is past all 100 |
| ES26a | Two channels. Due rows SI-1 to SI-4, the longest due first: the odd ones go through a channel that cannot be reached, the even ones through one that answers | A round; the same with rows that have waited 24 hours | One call to the first channel: SI-1 moves to its next pause and SI-3 is unchanged. SI-2 and SI-4 are sent in the same round. Only the rows of the first channel are given up |
| ES27 | ES25; the channel answers again at T + 5 h | Rounds | SI-1 is sent with the same message key and bytes (N25) as the first try; the row is gone |
| ES28 | The channel stays unreachable, last with "timeout after 120 s" | T + 24 h | `e-invoice.send-failed`, `e-invoice.channel-unavailable`; the message has "timeout after 120 s" and says it is not known whether the e-invoice arrived. A resend needs a reason (N29) |
| ES28a | Three due requests that have waited 24 hours, the channel still unreachable | One round | One call; all three failed |
| ES28b | ES28, and the last cause has several lines and control characters, an address with a password, a path and a query, a header, or 5,000 characters; or it is an error no channel reported | T + 24 h | One line of at most 200 characters without any of these, in the waiting row and on the document; or only the error's type. The register's status keeps its error in the same way |
| ES29 | A row at T with 3 failures | Restart; deliver the event again; read the pauses | The row is as it was: T, 3 failures, its next try, its cause; the pauses after failures 1 to 6 are 1, 2, 4, 8, 15, 15 minutes |
| ES29a | A send request with a format that throws `InvalidOperationException`; with a PDF that is never rendered; without a channel connection | Deliveries | Failed after 5; *(#907, #971)* a row at the first delivery, then as ES29v9; failed at once. No row for the first and the last |
| ES29c | A marked posting whose handling throws an unexpected error each time; an unmarked one | Five deliveries | `e-invoice.auto-send-refused` with `e-invoice.channel-rejected`; nothing recorded |
| ES29d | Auto-send on, SI-1 posted (marked) and SI-2 requested; the server is started again without the channel's connection | The subscriber gets both | SI-1: `e-invoice.auto-send-refused` with `e-invoice.channel-unavailable`; SI-2: failed with the same code. The same when both had waiting rows |
| ES29e | Due rows for SI-1, SI-2 and SI-3, in this order; reading SI-1's stored file throws; the channel is up | Rounds | In the first round SI-1 only moves to its next pause, and SI-2 and SI-3 are sent. SI-1 is failed at its fifth such error |
| ES29f | The channel was unreachable 10 seconds ago | The subscriber gets an unmarked posting; a request that is sent already; a request whose PDF is not rendered; a request with its PDF | `Ignored`; `AlreadyRecorded`; *(#971)* `Waiting`; `Waiting`. Only the last two have a row, and the channel is not called |
| ES29g | The channel was unreachable 10 seconds ago; due rows: one whose request a person's later step has finished, one that needs a call and has waited 1 hour | A round | The first is `AlreadyRecorded` and its row is gone; the round ends at the second, whose row is unchanged; no call |
| ES29h | The channel was unreachable 10 seconds ago; the rows, the longest due first: a request that has waited 1 hour; a request and an automatic send that have waited 24 hours; a request that has waited 24 hours and is finished already; one that has waited 24 hours and is not due yet | A round | No call. The first is unchanged; `e-invoice.send-failed` with `e-invoice.channel-unavailable`; `e-invoice.auto-send-refused` with `e-invoice.receiver-check-unavailable`; `AlreadyRecorded`; the last is unchanged and is given up in the first round after it is due |
| ES29b | PostgreSQL; two tenants with the same stream and version | Waiting rows | Kept apart |
| ES29i | Two companies of one tenant, each with its own SI-1 requested, the channel unreachable; then it answers for one, then for both | The subscriber gets both; rounds | Two rows; the first is sent and the other waits on; each company's file is sent once, from its own account and under its own key |
| ES29j | Auto-send; SI-1 waits; the server is started again without the module that has the format | A round | `e-invoice.auto-send-refused` with `e-invoice.format-unknown`; the document is *Refused* |
| ES29k | A waiting request and a waiting posting, made for a `test` channel; the server is started again with a `live` one of the same code; and the other way round | A round; or the log delivers the events again first | No call at all. `e-invoice.send-failed` and `e-invoice.auto-send-refused`, both with `e-invoice.channel-unavailable` and both environments in the text; no row is left. A request that a person's later step has finished is `AlreadyRecorded` |
| ES29k1 | Sent attempts of `local`, `test` and `live`, and one without an environment; the channel is `local`, `test`, `live` | `RefreshStatusesAsync` | Only the attempts of the channel's own environment are asked about; the one without counts as `local` |
| ES29l | PostgreSQL. SI-1 waits. The worker's lease connection is cut and another holds the lease; SI-1 becomes due and SI-2 is requested | Time passes; then the lease is free | No send while another holds the lease; then both are sent, once each |
| ES29l1 | PostgreSQL. Two servers, one operator; the connection that holds the lease is cut; six documents are requested | Both go on | Every document is sent in exactly one call |
| ES29l2 | PostgreSQL. Work under a lease: its connection is cut; it fails by itself; the database cannot be asked for the lease at first | The work asks before each step | It learns that the lease is gone, stops, and starts again under a new one; its own failure is thrown on; the database is asked again until it answers |
| ES29l3 | PostgreSQL. Work under a lease; the other end of its connection is gone, but the connection was never closed | A minute without an answer | PostgreSQL ends the connection's session, so the lease is free. A holder that never asks whether it still has the lease keeps the system's own times, and so does whoever uses the connection next |
| ES29m | The operator accepts SI-1 and the answer is lost | The next round | Sent again under the same key and answered "already sent"; one `e-invoice.sent`, with `alreadySent` true; the operator delivered one document |
| ES29n | Auto-send; another module's validator refuses `e-invoice.send` with `toy.credit-hold`; with one of the three codes that record nothing | The subscriber gets the posting | `e-invoice.auto-send-refused` with `toy.credit-hold`, and the document is *Refused*; nothing recorded |
| ES29n1 | SI-1 posted with auto-send, no connection for the channel; SI-2 waiting when the server is started again without it | The subscriber gets SI-1; a round comes to SI-2 | The log names each document with the code `e-invoice.channel-unavailable` |
| ES29o | The operator refuses with a text, code, field and rule of 100,000 characters, with line breaks, an address with a key, a NUL character; it reports a delivery detail like that | Send; `RefreshStatusesAsync` twice | Stored as one line of at most 200 characters each, without the key and without control characters. The second refresh records nothing |
| ES29o1 | The operator accepts with a message id that holds a NUL or has 100,000 characters; PostgreSQL too | Send; deliver again | `e-invoice.sent` with the id cleaned and cut; `AlreadyRecorded`; one call. An ordinary id is stored as it is, also with `/` and `?` |
| ES29p | The operator accepts; storing that fails 8 times; or from T + 23 h 50 min to T + 26 h | Deliveries and rounds | Never `e-invoice.send-failed`. In the end `e-invoice.sent`; one key; no row |
| ES29p1 | A send breaks 5 times in the channel with an unexpected error | Deliveries | Failed; the text says that the document may have arrived |
| ES29p2 | The operator accepts SI-1, or refuses it, and storing that fails; from T + 1 min it cannot be reached, or its connector breaks each time | Rounds; a restart at T + 1 h and SI-1 delivered again 6 times; rounds up to T + 30 h; then the operator answers | Never given up; the deliveries call nobody and throw nothing. In the end `e-invoice.sent`, or `e-invoice.send-failed` with the operator's own code and text; one key; no row |
| ES29q | A send, or a receiver check, that does not return, whether or not the connector heeds the cancellation; a time limit of *(#1010)* 3 s | The subscriber gets SI-1, and SI-2 a minute later | SI-1: `Waiting`, and the channel is paused; SI-2 goes on |
| ES29q1 | A delivery status that does not come; a time limit of *(#1010)* 3 s | `RefreshStatusesAsync`; again after 2 minutes, when it comes | `EInvoiceChannelUnavailableException`, nothing recorded and the lease given back; then the status is recorded |
| ES29q2 | Copy {A, B}; the list does not come, whether or not the connector heeds the cancellation; a time limit of *(#1010)* 3 s | Sync; again when it comes | `Failed` with `e-invoice.channel-unavailable`, the copy is {A, B}; then `Completed` |
| ES29r | A row whose event is not in the log; one whose event cannot be read because the log fails | Rounds up to T + 23 h 59 min; from T + 24 h | Both stay; the first is removed with one Error in the log, the second stays. Other rows go on |
| ES29s | Rows whose next try is 30 minutes, 31 minutes and 2 days ahead | A round | The first is left alone; the other two are sent |
| ES29s1 | SI-1 finds the channel unreachable at T; the clock is set back a day; the channel answers again | SI-2 is requested; a round a minute later | SI-2 waits without a call; then both are sent |
| ES29s2 | SI-1 and SI-2 wait since T, the channel stays unreachable; the clock is set back 2 days | The first round after that; a restart; rounds up to 24 h after it; the next tries | Both rows count from that round, also the one it did not reach; waiting; both given up |
| ES29t | Copy {A, B}; the channel lists C and an entry of 100,000 characters, or one with a NUL; PostgreSQL too | Sync | `Completed` and C is in the copy; or `Failed` with an error in the status and the copy is {A, B}. Either way the attempt is recorded |
| ES29t1 | Copy {A, B}; the new list cannot be stored | Sync; the next cycles | `Failed`, and recorded as such; the copy is unchanged; due again after an hour, not in the next cycle |
| ES29t2 | Copy {A, B}; a list of 2,000,000 entries and one of 2,000,001; a list with C, a number of 50 digits with spaces in it, one of 51 digits and one with a NUL | Sync | `Completed`; `Failed` with `e-invoice.register-not-stored`, a text that names the limit, and the copy unchanged; `Completed` with C and the 50 digits |
| ES29t3 | Never synced; the list cannot be stored; or the channel cannot be reached | Poll cycles | Due again after 15 minutes, not before; due in the next cycle |
| ES29t4 | The clock was set back: the last success or the last failed try lies a day ahead; it lies half an hour ahead | Poll cycles | Due; not due |
| ES29u | The channel fails with a text, or with an inner error, that has a password, a token and a bearer header; when sending, when checking a receiver and when listing | Deliveries, rounds, a sync | None of the three is in a row, on a document, in the register's status or anywhere in the log. The log has the cleaned cause |
| ES29v | SI-1 requested; its PDF could not be made | The subscriber gets the request | `Waiting`; a row with T, T + 1 min and the reason; `documents.render-requested` by the worker; no call, no pause |
| ES29v1 | ES29v; the PDF can be made again from T + 10 min; the server is started again and the log delivers SI-1 again | Rounds | Sent once, with the PDF, under the key of the request; no row |
| ES29v2 | ES29v; the PDF can never be made | Rounds up to T + 24 h and one pause | The PDF is tried at every try. `requested` until T + 24 h; then `e-invoice.send-failed` with `e-invoice.pdf-required`, "not sent" and the reason; no call, no row. With a reason a person sends it again: attempt 2 |
| ES29v3 | ES29v; the PDF that was asked for is not made for 2 hours, then it is | Rounds | One request for it, the row waits on with its first reason; then sent |
| ES29v4 | ES29v; the PDF that was asked for is never made | Rounds up to T + 24 h and one pause | Not failed after 30 tries; then as ES29v2 |
| ES29v5 | SI-1's PDF could not be made; SI-2 waits for a channel that answers again | A round that comes to SI-1 first | SI-2 is sent in it |
| ES29v6 | SI-1 has a PDF; making version 2 failed | The subscriber gets the request | Sent at once, with version 1 |
| ES29v7 | ES29v; the PDF is made at T + 2 h, but the channel cannot be reached from then on | Rounds up to T + 24 h and one pause | `e-invoice.send-failed` with `e-invoice.channel-unavailable`; it is not known whether it arrived |
| ES29v8 | Auto-send; the PDF of SI-1 could not be made | The subscriber gets the posting and the request | `Requested`, then as ES29v |
| ES29v9 | SI-1 requested; the renderer cannot be reached, so nothing is recorded; it answers again after 3 hours | The subscriber gets the request; rounds | *(#971)* The first delivery gives a row with T, due at once; no request for the PDF; then sent once with version 1, the only one |
| ES29v10 | ES29v9; the renderer never answers | Rounds up to T + 24 h and one pause | `requested` until T + 24 h; then `e-invoice.send-failed` with `e-invoice.pdf-required`, "not sent" and that the PDF is missing; no call, no row |
| ES29w | Channel `local`, `test`, `live` | `e-invoice.send`, also simulated; an automatic send | `e-invoice.send-requested` has that environment |
| ES29w1 | SI-1 waits after a lost answer; its row is lost; *(#971)* 3 hours pass | The server starts; a round | A row with *(#1010)* the request's time as its first failure, due at once, the environment of the request; then the same file under the same key; the buyer gets one document |
| ES29w2 | After a rollback: SI-1 pending without a row, SI-2 pending with one, SI-3 sent, SI-4 failed, SI-5 never requested, SI-6 pending in attempt 2 without a row | The send loop starts; a round | Rows for SI-1 and SI-6 (attempt 2) only; SI-2's row is unchanged; the two are sent |
| ES29w3 | ES29w1, the channel unreachable; the server is started again every 6 hours | Rounds up to T + 24 h and one pause | Given up once, 24 hours after the first start |
| ES29w4 | SI-1 requested in `test`, never tried; the channel is `live` now; and the other way round | The send loop starts, or the log delivers it; rounds | No call; `e-invoice.send-failed` with `e-invoice.channel-unavailable` and both environments in the text |
| ES29w5 | A pending request that does not say its environment, without a row; with a row | The send loop starts, or the log delivers it | `e-invoice.send-failed` with `e-invoice.channel-unavailable`, no call; with a reason a person sends it as attempt 2. With a row it is sent |
| ES29w6 | Requests without rows; two servers start at once; PostgreSQL too | Both go on | One row and one call for each |
| ES29w7 | 1,200 requests without rows | The send loop starts | 1,200 rows |
| ES29w8 | Three requests without rows; the events of one cannot be read | The send loop starts; again when they can | Two rows; then the third |
| ES29w9 | The channel's module says `test`, its connection `live` | The server starts | It does not, and names the channel and both environments; no call |

### Erratum, 22 Dec 2026: every worker's lease (#906)

*Decided by the orchestrator, 22 Dec 2026.* ES29l is about the e-invoicing worker. The other background workers took their
lease once at the start and never learned that it was lost, so two servers could work at the same time. The rule is now the
same for all of them. It stands here because the shared way (`SubscriberLease`) came with ES29l; no other spec is about all
workers.

**When the lease is lost** (its connection is cut by a network fault or a database failover), the worker:

1. stops: it makes no further call to anybody outside and sends no further batch or command;
2. takes the lease again when it can, by itself, also when there is no new work and no other server; then it goes on from its
   stored position;
3. does nothing twice and skips nothing. Command ids come from what triggered them, so a step that both servers try is
   committed once.

**When it asks.** With `SubscriberLease.EnsureHeldAsync`: in every round, also an empty one; and before each step, after the
work for the step was read and before anything is done with it. A step is one call to the outside or one command. A question
only at the start of a round is not enough: what was read then may belong to another server by now.

**What is under way.** A call that was already made cannot be taken back. Its answer is recorded, although the lease is gone;
the worker does not ask between the call and the record of its answer. If another server takes over before that record is
committed, it may make the same call again. The at-least-once rule of each worker is for that case, as for a crash: an
e-mail has the same Message-ID, and the tax authority is asked for the submission first. After a submission that fails, the
worker asks the authority once whether it has the return all the same. That question belongs to the submission and goes out
without asking for the lease: it changes nothing there, and only its answer tells what to record.

**The limit.** The answer about the lease is true for the moment it is given. In two rare cases two servers can still take the
same step: a machine stands still between the answer and the step for longer than the minute after which PostgreSQL gives its
lease away; or, after a failover, the former primary still answers its servers while the new one has given the lease to
another. A command is committed once even then. Rendering sends nothing, and an e-invoice and a tax return carry a key that
the other side recognises. E-mail is the exposed one: the message can go out twice, with the same Message-ID.

| Worker (its lease) | A step, which needs the lease | Also under the lease |
| --- | --- | --- |
| `inventory.costing` | One `cost.adjust` | The cycle pass: each `cost.settle-cycle`. The pass over the pending items (#924): each `cost.adjust` |
| `manufacturing.costing` | One `production.adjust-cost`, or another command of the worker | The period-end pass: each `production.settle-variances` |
| `number-series.index` | One `number-series.index-prefixes` | The same for all companies at the start |
| `documents.render` | One PDF from the renderer | — |
| `documents.email` | One message to the mail server | The sweep of messages that were put off |
| `bank.inbox` | One `bank-import.propose`, or a refusal recorded on the item | — |
| `e-invoicing.inbox` | One `e-invoice.receive`, or a refusal recorded on the item | — |
| `tax-returns.filing` | One submission to the tax authority | — |
| `e-invoicing.send` | ES29l to ES29l3 | — |

A new worker with a lease gets a row here and takes the lease with `SubscriberLease.RunWhileHeldAsync`.

**One start-up step takes no lease and needs none:** the upgrade of seller details (`slice-4/seller-master-data.md`), which every
server runs when it starts. Its command id comes from the tenant and the company (SM56), and the command is refused once the
company has details. Two servers that start together save one version for each company (SM73).

WL1 to WL9 are on PostgreSQL. "Each worker" is the first eight rows above. WL10 to WL16 were written with the code, and so were
the case of one round in WL2 and the last two checks of WL9: WL10 and WL11 are about the steps inside one piece of work, on the
in-memory kernel; the others are on PostgreSQL.

| # | Given | When | Then |
| --- | --- | --- | --- |
| WL1 | Each worker, idle; its lease connection is cut and another holds the lease | Two units of work come; time passes; then the lease is free | No step while another holds the lease; then both are done, once each |
| WL2 | Rendering, e-mail, tax filing; two units; the first call has no answer yet when the lease is cut and another holds it. The number series index, the two inbox workers and tax filing: both units are there before the worker looks, so one round brings both, and the first step is not recorded yet | The answer comes, or the first step is recorded; time passes; then the lease is free | The answer is recorded and no further step is taken; then the second unit is done. One step for each unit |
| WL3 | Each worker; servers a and b; the lease is cut until b holds it | Four units come | All are done once, and a takes no step |
| WL4 | One server; every lease is cut at once while there is no work | Time passes; then a unit comes for each worker | Every lease is held again, by a new session; every unit is done once |
| WL5 | One healthy server without work | Five seconds pass; then a unit comes for each worker | The same session holds each lease all the time |
| WL6 | The mail server put a message off; the lease is cut and another holds it | The message becomes due; then the lease is free | No call while another holds the lease; then the message is sent once |
| WL7 | A cost cycle that can always be settled; the lease is cut and another holds it | Time passes; then the lease is free | At most the settlement under way ends; then the pass goes on |
| WL8 | A server with every module | It has started | The session locks it holds are those of the nine workers above and no others |
| WL9 | The product's code | It is scanned | Nobody calls `AcquireAsync`; only the register sync calls `TryAcquireAsync`; whoever calls `RunWhileHeldAsync` also calls `EnsureHeldAsync`; no other code takes a session lock, except the two start-up locks. A worker class that asks through `BeforeStep` gets it wherever it is made, except for the preview of a document, which records nothing. Whoever follows the event log calls `RunWhileHeldAsync` |
| WL10 | Item costing and production costing: one event that makes three batches or more; a cycle pass and a period-end pass with two settlements each; a pass over the pending items of two locations | The worker does it; or the lease is lost at the first, second or third question, and the work comes again, to the same worker or to another | It asks before each batch and each settlement, after what it needs was read. A lost lease leaves the batches made before it and ends the work at once, also in a pass that goes on after an item or an order that fails. Then the rest is done once, with the batches of a worker that never lost its lease |
| WL11 | Rendering, e-mail, the two inbox workers and tax filing: one unit; also one that ends in a recorded failure or refusal | The worker does it; or the lease is lost at the question, and the unit comes again | It asks once, after everything was read; tax filing asks again between the question to the authority and the submission. It never asks between a call, or a refused command, and the record of it. Without the lease nothing is called, sent or recorded, and no attempt is counted; then the unit is done once |
| WL12 | Production costing as the server runs it; an order with a variance in November; another holds the lease | November ends in the company's time zone; time passes; then the lease is free | No `production.settle-variances` while another holds the lease; then one |
| WL13 | Servers a and b; another holds the lease of `number-series.index`; a new company | Server b starts; time passes; then the lease is free | Neither server goes over the companies while another holds the lease; then the company's index is made once |
| WL14 | A worker that follows the log under its lease; three events, of which the second fails twice and the last once; or no event at all, and the lock is lost | It runs | It is told of each failure with its number in a row, the event comes again, and none is left out. Without events it still ends when the lock is lost, and that is no failure |
| WL15 | The work on an event fails on a bug just as the server stops, which ends the work as a lost lease does. Production costing: the event reaches three orders and the first fails. An inbox worker: the last attempt at an item has failed, and recording that fails | The next server starts | The event is not skipped, as it is after a bug at another time (MF346, IN95). It comes again: all three orders are costed, and the item gets its `inbox.hand-on-failed`. COST116 says the same for item costing |
| WL16 | An inbox worker: the last attempt at an item has failed, and the database cannot record that at the moment: the connection is lost, a failover ends the session, conflicts do not end, or the lock table is full. Or it refuses the record each time | The database can again; or it never takes the record | The event is not skipped. It comes again, the attempts it had still count, and the item gets its `inbox.hand-on-failed`. A refusal that would come each time is logged instead, and the worker goes on to the next item, as before |

### Erratum, 23 Dec 2026: an error that comes each time (#964)

*Written with the code, 23 Dec 2026.* The workers above follow one log, in order, for all tenants. An event whose work fails
comes again, and until it is done or left, nothing behind it is done for anybody. So a worker must know which failures it may
wait for. The number series index, rendering and e-mail waited for every error of the database, also for one that would come
each time.

**A failure that passes** may be waited for without a limit: the database is away or too busy (a lost connection, a failover,
too many connections, a full disk), it is read-only for now (a standby, or a server whose disk is nearly full), it ended a
statement, conflicts go on for longer than the kernel's own attempts, or the lock table is full. Nothing behind the event could
be done meanwhile either. `SubscriberFailures.Passes` is the one place that knows these failures. It asks the database driver
which of its errors are transient, and adds two that the driver does not count: 25006 (read-only) and 57014 (statement ended).
A time limit that ran out passes too, also when no error of the database is around it (#1050): a lock or a server that did not
answer in time may do so later. The time limit of a text pattern does not, since the same text takes as long each time. Of
several failures together, one that passes is enough.

**Any other failure may come each time**: a value that the database refuses, a right that is missing, a bug. The event gets a
number of attempts, and then the worker goes on. It may do that only where the work is found again, or where a person sees
that it was not done.

| Worker | A failure that passes | One that may come each time | The work is found by |
| --- | --- | --- | --- |
| `number-series.index` | Waited for | 3 attempts, then an error in the log. The pass over the companies goes on with the next one and comes back to those that failed, with 3 attempts for each. A round that the database ended is none | The next pass: at the next start, or when the lease is taken again. Or the company's next number series |
| `documents.render` | Waited for | 5 attempts, then `documents.document-render-failed` with `document.render-error` (D23a) | A person, on the document: *Render again* |
| `documents.email` | Waited for | The message waits by itself, at most 15 minutes between two tries, and the others go on. After 5 attempts `email.failed` with `email.send-failed`. A message that the mail server took is never failed (E58): its record is tried until it is stored. While two records are missing, nothing new is sent (below) | A person, on the document; the worker, for a message that was taken |
| `bank.inbox`, `e-invoicing.inbox` | Waited for *(#1061)*. A content store that cannot be read counts as an attempt, unless a time limit ran out | 10 attempts, then `inbox.hand-on-failed` on the item (IN95). When the database refuses that too, an error in the log | A person, on the item, which is still new |
| `e-invoicing.send` | Waited for *(#1061)*, for at most 24 hours when the request may have reached the operator (WL41). What the operator's call throws counts as an attempt | 5 attempts, then `e-invoice.send-failed`, or `e-invoice.auto-send-refused` for a document that is sent by itself | A person, on the document |
| `inventory.costing`, `manufacturing.costing` | 3 attempts, then an error in the log | The same for an error of the database; at the first attempt for any other | The next pass over the pending items (#924); the order's next event. The close shows both as pending |
| `tax-returns.filing` | Waited for | **Waited for too.** A return that is left out would never be filed, and nobody would know | #444 is to give it another way |

**When the failure itself cannot be recorded** on a document, rendering and e-invoice sending do wait: the event comes again and
has one attempt each time. That record is small and holds no text that the database could refuse, so when it is refused, the
records of other documents are too. And a *Render again* that is left out would stay pending, which refuses every later one
(D24c).

**When the answers to two e-mails cannot be recorded**, nothing new is sent, for any tenant, until one of them is recorded. Only
the two records are tried meanwhile. The worker has such an answer in its memory alone, so after a restart the message goes out
again, and the daily limit counts records (E47), so it would stop nothing. One record that is refused may be a matter of that
message, and the others go on; a second one says that it is not. Two messages can therefore stop the new e-mails of everybody.
That is on purpose: an invoice that comes late is better than one that comes again after each restart. The log has an error when
the sending stops and a line when it goes on, and the home queue shows each message that waits for more than 30 minutes (E53).

**What the renderer or the mail server answered** is stored without the character U+0000, with U+FFFD in its place. PostgreSQL
cannot store that character, so with it in an answer somebody outside could cause an error that comes each time.

**A country pack** follows no log, but it asks the same question *(#1061)*: a failure of the moment is no try of the version, which
stays due for the next tick (auto-pack-updates, AP43a). The other companies go on.

**The limit.** Work that takes longer than its time limit each time is waited for, whether the limit is the driver's, the server's or
its own, without an end by rendering, e-mail, the inbox workers, e-invoice sending, tax filing and the number series index, and what is behind it waits
too, for every tenant. So that somebody sees it, the log has an error when one event has waited for an hour, and again each hour:
the worker, the event and the types of the failure, nothing of its content (WL40). A wait that the other side asks for is a normal
one and gives no such error: a tax authority that is still at work on a return. A failed tick of the pack updates is an error in
the log each time.
A failure that no worker expected is an error in the log each time already. While the database is away altogether, no worker has a
lease, and the log has a warning at each try to get one.
The pass of the number series index does not wait: it ends its round there, and gives up after five rounds. The companies behind that
one then get their index at the next start, under the next lease, or with their next number series.

**The upload of a bank statement** is no worker, but it asks the same question. A part whose import fails for a while, or with any
other error of the database, is listed as failed after those that are in the books (bank.md, B127), so that nobody has to guess
which ones are. `SubscriberFailures.PassesOrIsOfTheDatabase` is the check of the upload and of the two costing workers.

WL17, WL21, WL23, WL30, WL34, WL35, WL37, WL38, WL40 and WL41 are on the in-memory kernel or on none, WL18 to WL20, WL24 to WL27,
WL31 to WL33 and WL36 on
PostgreSQL, WL22 and WL39 on both.

| # | Given | When | Then |
| --- | --- | --- | --- |
| WL17 | Failures of PostgreSQL, of the connection to it and of the kernel, plain and inside another; and a bug | It is asked whether they pass | Yes: a shutdown or a failover, no connection, too many of them, a full disk, a read-only database, a statement that was ended, conflicts that do not end, a full lock table, a time limit that ran out (WL30). No: a value or a text that is refused, a broken rule of a table, a missing right or table, an error that a trigger raises, the bug |
| WL18 | A new company; the connection is lost, or a failover ends the session, each time its number series index is made, more often than an event has attempts | The database can again | The index is made; nothing was skipped |
| WL19 | Two new companies; the database refuses the first one's index each time | The worker follows the log; later a server starts for which the database takes it | The second one's index is made and the worker reaches the end of the log. The log has an error with the first company and the failure. The next start makes its index |
| WL20 | Three companies without an index; the database refuses the first one's each time; or the connection is lost at the first one, twice; or lost once, and then the first one is refused each time; or the first one is refused each time while the connection is lost at the second one, three times | A server starts | The other two get theirs in the same round. The first has 3 attempts, and then the log has an error with it. When the connection is lost, the round ends there and starts again; that is no attempt of the company, and one that has had its 3 is left out |
| WL21 | Rendering; the database cannot store the record of a PDF for a while; or refuses the one of SI-1 each time; or refuses the record of the failure too | The events come again, more often than an event has attempts | It is waited for, then the PDF is there. SI-1 gets `document.render-error` after its attempts, and SI-2 is rendered. The request stays pending until the database takes the failure; the first attempt after that records it |
| WL22 | The mail server took message 1, and the database refuses the record of that each time; message 2 is requested too | The worker follows the log; then time passes; then the database takes the record | Message 2 is sent. Message 1 stays `requested`, with an error in the log; it is tried again after a wait, never sent again and never failed. Then it is `sent`. A message that cannot be sent at all, and whose failure the database refuses too, fails at the first try after the database takes that. Two messages like message 1 stop the new e-mails of everybody, on purpose, rather than send invoices twice (WL24) |
| WL23 | What the renderer answered, what the mail server answered when it took or refused a message, or why a message was given up holds the character U+0000 | It is recorded | The record has U+FFFD there |
| WL24 | Messages 1, 2 and 3. The mail server takes 1, and refuses for good the recipient of 2, which is another company's. The database refuses every record | The worker follows the log; time passes; then the database takes the record of 1; then every record | 3 is not sent, and that is no failed try of it. The records of 1 and 2 are tried again each time that they are due. Once 1 is recorded, 3 is sent, although 2 is still refused. Nothing is sent twice. The log says once that nothing new is sent and once that it goes on |
| WL25 | The mail server took a message; its record is refused, or the connection is lost before it. This server loses its lease, and another one sends the message and records it. The same again with a second message. Messages 2 and 3 are requested while the other server has the lease | This server has its lease again | 3 is sent at once: an answer that another server has recorded since does not count, and the log has no error that nothing new is sent. This server sends neither message again |
| WL26 | An earlier server left two requested messages, and the stored request of the first cannot be read; or a message waits, and the search for requested messages fails each time | A server starts; time passes | The second one is sent; the message that waits has its turn. The log has the unreadable message once, and the search that failed once a minute. The unreadable one stays `requested` |
| WL27 | A message fails each time for a reason of its own | It is tried until it is given up, or, once the mail server took it, until it is recorded | The log has an error with the failure for the first attempt and when the attempts have run out, and a warning without the stack for each other one |
| WL30 | A time limit that ran out, plain and inside another; the time limit of a text pattern; several failures together | It is asked whether they pass | Yes; no; yes when any of them does, whichever comes first |
| WL31 | A new company; its number series index runs into a time limit, more often than an event has attempts | It goes through | The index is made; nothing was skipped |
| WL32 | An event of two items: one fails on a bug, the other runs into a time limit twice; or an item meets, each time, a value that the database refuses, or a text pattern that takes too long | The costing worker gets the event | The third delivery costs the second item; the event is skipped after 3 attempts, after 1, and the item waits for the next pass |
| WL33 | An event that settles overhead; one order runs into a time limit each time, or the database refuses a value; or a text pattern takes too long | The production costing worker gets the event | It is skipped after 3 attempts; after 1 |
| WL34 | A file with statement A in three parts and statement B; the third part of A runs into a time limit, or the database refuses it | It is uploaded; it is uploaded again | Parts 1 and 2 and B are listed as imported, part 3 as `bank-file.import-failed`; then part 3 is imported and nothing is there twice. A text pattern that takes too long fails the request as any bug does |
| WL35 | Rendering and e-mail; a time limit, or the time limit of a text pattern, or a renderer or mail server that was reached and did not answer in time | It is asked whether they wait for it | Yes; no; no, also inside another exception |
| WL36 | An inbox item; the database is away, or its time limit runs out, more often than an item has attempts | The worker gets the item each time; then the database can again | The item is handed on; it has no refusal |
| WL37 | A send request, new or with a waiting row; the database fails before the call, more often than a request has tries | It comes again from the log, or in rounds; then the database can again | It is sent once. No `e-invoice.send-failed`, and no row for the one from the log |
| WL38 | The channel's call for SI-1, a send or a receiver check, throws a time limit or an error of a database each time, plain or inside another | The log delivers SI-1; then SI-2 | SI-1 is given up after 5 tries, as `e-invoice.channel-rejected`. SI-2 goes on. A request that has waited 24 hours is given up at the first such try, also when the operator gave no answer in time |
| WL39 | An inbox item, or a send request; failures of the moment and bugs, mixed | It comes again | Only the bugs use up the attempts: it is given up at the tenth, or at the fifth |
| WL40 | A worker that waits for one event | An hour passes; another; the event is done and another one fails; the log itself cannot be read meanwhile; or it waits because a tax authority is still at work, or it fails on a bug | One error in the log for each full hour, with the worker, the event and the types of the failure, and nothing of its content. The hour begins anew with another event, not with a log that cannot be read. Under a new lease an event waits only when it is delivered again. None for the authority at work or the bug; an authority that cannot be asked gives it. Every worker under a lease has this. A waiting row that is still there after its 24 hours is such an error too, each hour |
| WL41 | SI-1 requested; the operator accepts it, and for 25 hours neither the answer nor a row can be stored. Or rows can be stored again after 23 hours, and the operator cannot be reached. Or SI-1 is 30 hours old and never reached the operator. Or nobody can say whether it did. Or the operator is away at first, so SI-1 has a row, and then it accepts while nothing can be stored for 30 hours | The log delivers SI-1 each hour, and the rounds try the row | No call after 24 hours; then `e-invoice.send-failed` with `e-invoice.channel-unavailable`, and it is not known whether it arrived. Or a row whose 24 hours count from the request. Or it is sent. Or it fails as in the first case. Or, with the row, no call after 24 hours while nothing can be stored; then one, and `e-invoice.sent` |

### Erratum, 23 Dec 2026: whose event it is (#998)

*Decided by the orchestrator, 23 Dec 2026.* All tenants of a database share one event log, and an event does not say whose it
is. A worker finds that through the command that made the event. For that the workers restored the whole stored command: its
type, its content, who gave it and why. A command of a type that this version no longer knows cannot be restored. Its event then
came again without end, and the worker stood still for every tenant. The tenant has a column of its own, and the workers need
nothing else.

**The rule.** Whoever works for every tenant reads that column only (`PostgresKernel.FindTenantAsync`): each of the nine workers
above for an event, the search for e-mails that wait, the pass over the pending items, and the upgrade of seller details. A
command that cannot be restored has its tenant all the same, so it holds up nobody. An id that no command has gives no tenant,
and that event or company is left out, as before. A warning in the log names it.

**Only they may ask.** The question names no tenant, so the answer may be another tenant's id; it says nothing else of the
command. No interface of the kernel has it. REST, the MCP tools, the modules' queries and the plugins do not call it.

**The limits.** What shows a command to people still restores it: explain, the activity log, and who asked for an e-mail. One that
cannot be restored fails there, for whoever looks at it. Production costing explains a posting on an account of a fixed overhead
rule. When that fails, the event is skipped and logged (5405), and the month's overhead is settled again only after another
posting there or a change of its hours or its period. An event that itself cannot be read still stops every worker, because the
kernel cannot deliver it.

| # | Given | When | Then |
| --- | --- | --- | --- |
| WL28 | The nine workers; from the first command on, no stored command can be restored, because this version does not know its type | Two units of work come for each worker | Every unit is done once. The read alone: the tenant of such a command is found, also with two tenants in the database, while restoring it fails; an id that no command has gives none. An event or a company whose command is not in the database is left out, and the worker or the upgrade logs a warning about it |
| WL29 | The product's code | It is scanned | Whoever follows the event log restores no stored command, and finds the tenant with `FindTenantAsync`. Neither do the classes that get its events. The scan does not follow a call into another class, so it does not see that production costing explains a posting (the limits above). Only hosted workers and the upgrade of seller details call `FindTenantAsync`, and it is on no interface of the kernel |

### Erratum, 23 Dec 2026: a PDF that is late, and requests without a row (review of #971)

*Decided by the orchestrator, 23 Dec 2026, from the review of #971.* Two rules of 22 Dec held up more than they should, and a
few texts said more than is known.

**A PDF that is not there yet holds up nothing** (decisions 13 and 14a). Such a request was delivered again up to 30 times,
with pauses of 2, 4, 8 and up to 60 seconds: some 25 minutes per invoice, during which no company's e-invoice was sent and the
requests without a row (11a) were not looked for. Now:

1. Its first delivery writes the row, due at once, and the log goes on. Every round tries it, and its 24 hours count from that
   delivery. Nothing is asked for: the documents module is still at it.
2. Between the rounds the server looks for the PDF after 2, 4, 8, 16 and 32 seconds and then every minute, so an invoice whose
   PDF is a few seconds late goes a few seconds late, as before. These short waits are kept in memory and count the time that
   really passes. They only make the try of a row that is due come sooner: they never send a row that is not due by its own
   rule, and a restart loses nothing but them; the next round tries the row.
3. A PDF that could not be made, or that was asked for again and is not made yet, waits with the pauses of decision 11 and is
   asked for as 14a says. Both end after 24 hours with `e-invoice.pdf-required`.
4. The send loop's warning that the log is held up (4923) is now only for an event that cannot be delivered at all.

**"Not sent" only when it is known** (14a). A request given up without its PDF says that the e-invoice was not sent only when
no try of it can have reached the channel. When one may have, the text says that it is not known whether it arrived, as
decision 12 does: a try whose answer was lost before the PDF left the content store, or a try by an earlier version, which
sent without the PDF.

**Requests without a row** (11a):

- A request made more than 24 hours ago that a try may have reached the channel with is not sent again by itself (ES29w1a).
  Without such a try it gets its row at any age (ES29w1b). ES29w1 now says 3 hours.
- Only two requests are left out until the server starts again, logged once (4924): one whose stream has no send request,
  and one whose stream holds an event of a module that is not installed (ES29w11). Any other failure to look at a request,
  also one nobody foresaw, leaves the search unfinished; it is logged the first time (4921), not at each look after it, and
  the send loop looks again after 1, 2, 4 and 8 minutes and then every 15 (ES29w10). A listing that fails is logged the
  first time since it last worked (4922), per tenant, also when the search was unfinished already, and waits the same
  (ES29w14a).
- A request whose try may have reached the channel and that is found within the 24 hours gets a row whose 24 hours count
  from the request, not from now (ES29w1, ES29w1c). Else a request found after 23 hours could be tried until the 47th, when
  the channel need no longer know its key.
- The pending requests are read page by page, and only their stream and attempt are kept. Finding them without reading every
  sent invoice is #982.
- They are looked for once the log has delivered what it had when the server got the lease, again each time it gets the lease,
  also in the same process, and again a minute after a listing that failed (ES29w12 to ES29w14).

**Smaller points.** A request is sent in the environment it was asked in; only an older one, which does not say it, goes by its
row's. A channel's module must say its environment: `EInvoiceChannelInfo.Environment` is required and has no default. The
attempt has that environment from its request on, so `outbound-e-invoice` shows it while the request is pending and after it
failed, not only once it was sent (ES7a).

**Known limit.** The requests without a row are looked for in the tenants this server serves (`TenancyGuard`), has worked for
since it started, or has waiting rows of. Outside Development and Testing a database with more than one tenant serves none
(#449); then only the last two count.

Changed rows: ES29a, ES29f and ES29v9 (a row at the first delivery) and ES29w1 (3 hours, and the first failure at the time
of the request). ES29q, ES29q1 and ES29q2 have a time limit of 3 s: with 200 ms, the call that does return could miss it on a
loaded machine, or the limit could run out before the call that does not return had started.
The rows below were written with the code. ES29a5 and ES29w12 to ES29w14a are on the server and PostgreSQL, with a clock that stands still unless the test moves it.

| # | Given | When | Then |
| --- | --- | --- | --- |
| ES29a1 | SI-1 requested; its PDF is not there | The first delivery; then the short waits | `Waiting` and a row at T, due at once. A try after 2, 4, 8, 16, 32, 60 and 60 seconds, none earlier; the row stays due at T, with 8 failures; no call. Once rendered, sent at the next look, with its PDF; no PDF was asked for |
| ES29a2 | SI-1's PDF was not there at its first try; at the next, the channel cannot be reached | Minutes pass; the channel answers again | The row waits its pause (T + 2 minutes, 2 failures); no short wait brings it forward and no call is made |
| ES29a3 | SI-1 waits for its PDF, which is made now | The server starts again; minutes pass | No short wait is left and nothing is called; the next round sends SI-1 |
| ES29a4 | SI-1 without a PDF, then SI-2 with one | The subscriber gets both | SI-1 waits in a row; SI-2 is sent at once |
| ES29a5 | ES29a4 on the server: SI-1's PDF was rendered and is gone from the content store | The server starts; then the PDF is back | SI-2 is sent; SI-1's row is due at once and SI-1 was not offered. Then SI-1 is sent within seconds; one version of its PDF, none asked for |
| ES29v11 | SI-1 went to the operator with its PDF and the answer was lost; then the PDF is gone from the content store | Rounds up to T + 24 h and one pause | `e-invoice.send-failed` with `e-invoice.pdf-required`; it is not known whether the e-invoice arrived |
| ES29v12 | An earlier version sent SI-1 without a PDF and lost the answer; the PDF is never there | Rounds up to T + 24 h and one pause | As ES29v11 |
| ES29w1a | ES29w1, but 30 hours pass | The server starts | `e-invoice.send-failed` with `e-invoice.channel-unavailable`; it is not known whether it arrived; no row and no call |
| ES29w1b | SI-1 requested and never tried; it has no row; 30 hours pass | The server starts; a round | A row with now as its first failure; then sent |
| ES29w1c | ES29w1, but the server starts 23 hours after the request; the channel cannot be reached | Rounds up to T + 24 h and one pause | A row with T as its first failure; tried for an hour; then `e-invoice.send-failed` with `e-invoice.channel-unavailable`; it is not known whether it arrived; no further call |
| ES29w4a | SI-1 requested in `test`; its row says `live`; the channel is `live` now | Rounds | As ES29w4: the request's environment counts, not the row's; no call |
| ES29w10 | SI-1 to SI-3 without rows; reading SI-2 fails: an I/O error, a time limit, the database, a conflict, a transient result, one of these inside another error, several, or a failure nobody foresaw | The send loop starts; again; then when SI-2 can be read | SI-1 and SI-3 get rows; unfinished twice, logged once (4921); then SI-2's row |
| ES29w11 | SI-1 to SI-3 without rows; SI-2's event is of a module that is not installed, or its stream has no send request | The send loop starts; again; then the server starts again | Finished; logged once (4924); SI-2 is not read again; after the start it gets its row |
| ES29w12 | SI-1 lost its row; a transaction that began before SI-2's posting is still open | The server starts; rounds pass; the transaction ends | SI-1 is not offered until the log has delivered SI-2's posting; then it is sent once, under its key |
| ES29w13 | The start gave SI-1, which had lost its row, a row; SI-1 loses it again | Rounds pass; the lease connection is cut | No round offers SI-1; once the same server has the lease again, it is sent once, under its key |
| ES29w14 | SI-1 lost its row; the waiting sends cannot be read when the server starts | The server starts; then they can be read | The failure is logged once (4922) and nothing is offered; a minute later SI-1 is found and sent once, under its key |
| ES29w14a | SI-1 lost its row, and no waiting row can be written: the search cannot give SI-1 one | The server runs; the waiting sends cannot be read for 20 minutes; they can for a while, then cannot again; then rows can be written | SI-1's failure is logged once (4921). The failed listing is logged once while it lasts and once more when it fails again (4922), though the search was unfinished already. SI-1 is sent once at the end, under its key, and no row is left |
| ES7a | A request in `test` or `live` | Requested; then failed | `outbound-e-invoice` shows that environment both times |

The property of 11a: under any mix of deliveries, lost rows, lost and kept answers, an unreachable channel, restarts and a
channel in another environment, every pending request has a row once the send loop has started. Then each ends once, none
went to the channel under two keys, and the buyer got none twice.

### 4. Receiving

Now is 5 Nov 2026 12:00 UTC unless stated.

| # | Given | When | Then |
| --- | --- | --- | --- |
| ES30 | A mailbox channel, no offers stored | Poll | Listed from 6 Oct 12:00 |
| ES31 | Done offers dated 1 Nov 10:00 and 3 Nov 10:00 | Poll | Listed from 2 Nov 10:00 |
| ES32 | As ES31 plus a pending one dated 2 Nov 08:00 with 4 attempts; then with 5 | Poll | From 1 Nov 08:00; from 2 Nov 10:00 |
| ES33 | An offer dated 1 Jan 2099, first listed now, and one without a date | Poll; poll again on 9 Nov 12:00, both done, the 2099 one listed again | Stored with 5 Nov 12:00; both downloaded. The second poll lists from **4 Nov 12:00**, so an invoice offered on 6 Nov is found |
| ES34 | The list holds `m-1` (done) and `m-2` | Poll | Only `m-2` is downloaded and received (N37) |
| ES35 | `m-1` fails to download with an answer, `m-2` is fine | Poll | `m-2` received; `m-1` has 1 attempt with the error; the outcomes are `Retry` and `Received` |
| ES36 | ES35 repeated | Polls 2 to 5 | Attempts 2, 3, 4, 5; with the fifth `e-invoice.message-set-aside` through `e-invoice.record-message-set-aside`. It is in `e-invoice.mailbox-problems` with the error, its environment and the channel's own id |
| ES36a | ES36; still listed | Polls 23 h 59 min and 24 h after the last try; when it is not listed any more | Not downloaded; downloaded once; not downloaded. A failure records no second event |
| ES36b | ES36a succeeds | — | Received; it is no longer in `mailbox-problems` |
| ES36c | ES36a delivers a file we already have (N38) | — | Outcome `DuplicateFile`; `e-invoice.message-settled` through `e-invoice.record-message-settled`; it leaves `mailbox-problems` and the closing warning. A `DuplicateFile` that was never set aside records no such event |
| ES36d | The worker dies after the fifth failure, before the event; the worker died during all five downloads, so no error is stored | Next poll | The event is recorded first, also when the listing then fails; `m-1` is not downloaded. The event has the stored error; `e-invoice.message-not-available` |
| ES37 | ES36 | A person: `e-invoice.retry-message` with the row's `inboundId`, reason "The operator fixed it"; then again | `e-invoice.message-retry-requested`; no new event. The next poll sets the attempts to 0 and downloads it, also when it is no longer listed |
| ES37a | ES37, and it fails 5 more times | Polls | The attempts are set to 0 once only, not at every poll. A second `e-invoice.message-set-aside` with another command id; it can be retried again |
| ES38 | — | `e-invoice.retry-message` by an agent; for an unknown id; for a message that was received; that was settled | `e-invoice.needs-person`; `e-invoice.message-not-set-aside` (`inboundId`) for the others |
| ES39 | `m-1` and `m-2` listed; no connection at `m-1` | Poll | `EInvoiceChannelUnavailableException`; both have 0 attempts; the lease is ended; the poll's error is shown |
| ES39a | `m-1`, `m-2`, `m-3` listed; no answer for `m-1` and `m-2` | Poll | As ES39: stopped before `m-3`, all have 0 attempts. The next poll starts with `m-3` |
| ES39b | `m-1` to `m-5` listed; `m-1` gets no answer; `m-2` is received; `m-3` and `m-4` get no answer | Poll | Stopped before `m-5`; the outcomes of the four are returned; `m-1`, `m-3` and `m-4` have 1 attempt; the poll's error is shown. The next poll starts with `m-5` |
| ES39d | `m-1` gets no answer; `m-2` is refused; no connection at `m-3` | Poll | Stopped; `m-1` and `m-2` have 1 attempt, `m-3` has 0 |
| ES39c | Only `m-1` and `m-2` in the mailbox, never answered | A poll every 10 minutes | No attempt is kept for 24 hours; then they count, and both are set aside after 5 more polls |
| ES40 | The worker dies after `m-1`'s download, before recording | Next poll | `m-1` had 1 attempt; it is received now, once |
| ES41 | The listing is refused | Poll | No outcome; the channel status shows the time and the error. The next successful poll clears it |
| ES42 | A message with random bytes; one with D1's bytes under a new id | Poll twice | `unreadable` recorded (N43); `DuplicateFile`; neither is downloaded again |
| ES43 | A format that finds a PDF in the file; the channel delivers none; delivers another; delivers a PNG | Poll | `pdfSha256` is the file's PDF; the channel's PDF; the file's PDF |
| ES44 | PostgreSQL; two companies and two tenants | Poll each | Offers, attempts and errors never mix |
| ES45 | Two instances sharing the lease store; four messages, 3 minutes each to download | A polls; B polls at minutes 4 and 10 | B: `PollInProgress` both times and no call. A renewed the lease before the listing and before each download, and receives all four |
| ES45a | A channel that waits 3 minutes in `WaitToListAsync`; then 3 minutes for the list | A polls; B polls at minute 5 | The lease was renewed after the wait and before the listing; B: `PollInProgress` |
| ES46 | ES45, but A's lease is taken over during `m-2` | A goes on | A stops before `m-3`; no message is recorded twice |
| ES47 | ES36, offered on 5 Nov (without a date: first seen on 5 Nov) | The close check for November; December; after it was received or settled (ES36c) | The warning `e-invoice.message-not-received` with the message id and the date; none; none |

### 5. Connecting

| # | Given | When | Then |
| --- | --- | --- | --- |
| ES50 | Set up with an onboarding channel | A person: `e-invoice.connect-channel` | `e-invoice.channel-connect-requested` (channel, `sendOnly` false, the described environment) on `e-invoicing.connection/{company}:{channel}`; pending `connect`, not connected |
| ES51 | ES50 | The outbound worker; the channel accepts with detail "Confirm it at the register" and `ConfirmBy` 12 Nov 10:00Z | `e-invoice.channel-connected` (environment, detail, `confirmBy`) through `e-invoice.record-connection-result`; connected, nothing pending, the detail and the day shown |
| ES52 | ES50 | The channel refuses "Another operator is active" | `e-invoice.channel-connection-failed` (operation `connect`, code, message); not connected, the error shown; connecting again is allowed and clears the error when it succeeds |
| ES53 | Connected | A person: `e-invoice.disconnect-channel`; the channel accepts; refuses | `…-disconnect-requested`, then `e-invoice.channel-disconnected`; still connected, with the error |
| ES54 | — | Connect: by an agent; not set up; on a channel without onboarding; while one is pending; without a reason | `e-invoice.needs-person`; `e-invoice.not-set-up`; `e-invoice.connection-not-needed` (`channel`); `e-invoice.connection-pending` (`channel`); the kernel's reason error |
| ES55 | Never connected | Disconnect | Accepted (decision 24) |
| ES55a | Connected | Connect again; the channel accepts; refuses because the agreement exists | Connected with the new detail; still connected, with the error |
| ES56 | ES50; the channel is unreachable | 24 hours of rounds | Waiting, still pending; then failed with `e-invoice.channel-unavailable`; nothing pending |
| ES57 | ES51 done | The event is delivered again; `record-connection-result` with nothing pending | `AlreadyRecorded`, the channel not called; `e-invoice.connection-not-pending` |
| ES57a | ES50; the worker dies after the channel accepted; the channel refuses the repeated request | The event is delivered again | `e-invoice.channel-connection-failed` with the channel's text; sending and receiving work (ES58) |
| ES58 | Not connected | Send SI-1; poll | Both run |
| ES59 | ES51; the register synced on 12 Nov 09:00Z; 13 Nov without the company; with it; ES51 as send-only, 13 Nov without it | Query `e-invoice.channel-status` | `confirmationMissing` false; true; false; false |

### 6. Sending

| # | Given | When | Then |
| --- | --- | --- | --- |
| ES60 | `ReportsStatus` false, SI-1 sent | `RefreshStatusesAsync` | No outcome, no call, no lease; status `sent` |
| ES61 | A channel whose `DocumentId` is `X-{documentNo}`, e-arve format | Send SI-1; deliver again | `Invoice/@invoiceId` is `X-SI-1`; `InvoiceNumber` and `PaymentId` are SI-1, `PaymentDescription` is "Arve SI-1"; the bytes are identical |
| ES62 | The same channel answers `Y-{documentNo}` from now on, before the redelivery | Deliver attempt 1 again; then attempt 2 | Attempt 1's stored bytes with `X-SI-1`; attempt 2 has `Y-SI-1` |
| ES63 | Environments `test`, `live`, `local` | Serialize SI-1 | `Header/Test` YES, NO, absent; it is the first child of `Header` |
| ES64 | The channel answers "already sent" with detail "sent on 1 Nov" | Read `outbound-e-invoice` | The attempt is `sent`, with `alreadySent` true and that detail |
| ES64a | ES64 | Open SI-1 in the web | A warning, "The operator already had an invoice with this number. Check that it is this invoice, not one sent from another system." / "Operaatoril oli selle numbriga arve juba olemas. Kontrolli, et see on sama arve, mitte teisest süsteemist saadetud.", and the detail as plain text |
| ES65 | A document id set | Serialize in Peppol | The same bytes as without it |

### 7. The e-arve file

| # | Given | When | Then |
| --- | --- | --- | --- |
| ES70 | **Needs #503.** Buyer as in its BA23 (street, second line, postal code, city); seller Narva mnt 5, 10117, Tallinn | Post, send | Both `LegalAddress` have `PostalAddress1`, `City`, `PostalCode`, `Country` in this order; the buyer's `PostalAddress1` is "Näite tee 1, Korpus B" and there is no `PostalAddress2` |
| ES71 | **Needs #503.** Buyer with a one-line address (its BA25); a seller snapshot from before this change | Send | No `LegalAddress` for either, and no empty `ContactData` |
| ES71a | **Needs #503.** A buyer with city and postal code but no street (its BA26b); an erased buyer (its BA27a) | Serialize | No `LegalAddress` for either |
| ES72 | SC-1 | Build; serialize; parse | The model has the seller's accounts; `PayToAccount` before `PayToName`; `ItemAmount` −3 and −1, `ItemSum` −300.00 and −50.00; `PaymentTotalSum` −434.00, `TotalToPay` 0.00, `Payable` NO; `PaymentDescription` "Kreeditarve SC-1"; parsed quantities 3 and 1 |
| ES73 | A credit note file with positive quantity and negative sum; a line going the other way | Parse | Quantity positive for the first; negative with a negative amount for the second |
| ES74 | One model per rule E-ARVE-02 to 07, and one that breaks three | Validate | Exactly that rule on its field; all three |
| ES75 | VAT number "EE 100 000 001", account "ee38 2200 2210 2014 5685", BIC "lhvbee22" | Validate, serialize | Valid; written as `EE100000001`, `EE382200221020145685`, `LHVBEE22`, the last one also as `PayToBIC` |
| ES76 | A name of 101 characters, a description of 501, a postal code of 11, a reference "RF18 5390", price 1.23456, quantity 0.33335 | Serialize | 100, 500 and 10 characters; 70 in `PayToName`; no `PaymentRefId` and no `PaymentReferenceNumber`; `1.2346`; `0.3334` |
| ES76a | SI-1 (N66) | Serialize | As N66, and also `AppId` `NewDay` between `FileId` and `Version`; `PaymentReferenceNumber` 13 between `InvoiceNumber` and `InvoiceDate`; `Currency` EUR in the block's `VAT` after `VATSum`; `RowNo` 1 and 2 first in the lines; `PaymentDescription` "Arve SI-1" |
| ES76b | A street of 101 characters, a city of 140, a post code of 11, for the buyer and for the seller; exactly 100, 100 and 10; a character of two halves at the limit | Serialize; print the invoice | 100, 100 and 10 characters; unchanged; the character is left out whole. The print and the model have the full text |
| ES76c | Random invoices and credit notes, quantities of up to 5 decimals, prices of up to 6 | Serialize | `ItemAmount` and `ItemPrice` have 4 decimals; `ItemSum`, the VAT, every total and `PaymentTotalSum` are the invoice's own to the cent, and the lines add up to them |
| ES77 | A line in `OUTSIDE-SCOPE` and one in the tenant's category `DEPOSIT` (outside scope, note "Tagatisraha") | Send; parse | Two blocks: one with `KMS15-4-1` as in N68a, one with `VATEX-EU-O` and "Tagatisraha". Both lines are read as O. In Peppol there is one O group, as today |
| ES78 | `DEPOSIT` without a note | Serialize | The reference's text is `VATEX-EU-O` |
| ES79 | A reference " kms15-4-1 " | Parse | O (the missing test row of #340) |
| ES80 | SI-1, SC-1, mixed and outside-scope invoices, one-line addresses, ES76's model | Validate against the official schema, when `NEWDAY_EARVE_XSD` names a local copy | No problem anywhere in the file, not only inside `VAT` |

### 8. Contracts and the page

| # | Given | When | Then |
| --- | --- | --- | --- |
| ES90 | The server distribution | Build contracts | Connect, disconnect and retry-message are REST, MCP and UI commands with en and et labels; `record-connection-result`, `record-message-set-aside` and `record-message-settled` are internal. Scopes: connect and disconnect `setup.admin`, retry-message `e-invoice.inbound` |
| ES91 | ES41, ES51, ES25 and a synced register | Query `e-invoice.channel-status` | One row: channel, environment, connection (`connected`, `sendOnly`, `pending`, `detail`, `confirmBy`, `error`), `confirmationMissing`, `reportsStatus`, `lastReceiveAt`, `lastReceiveError`, `registerSyncedAt`, `registerCount`, `registerError`, `ownCompanyListed`, `waitingCount`, `waitingSince`, `waitingError` |
| ES92 | An agent reads ES91 | — | `detail` and the four errors are untrusted text and are redacted as such |
| ES93 | Not set up; no register; no mailbox | Query | No row; the fields that do not apply are null |
| ES94 | The web | Open the e-invoicing setup | The status, *Connect* / *Ühenda operaatoriga*, *Disconnect* / *Lõpeta ühendus*, how many documents wait and since when, and the messages set aside with *Try again* / *Proovi uuesti* |

## Invariants (property-tested)

- **No automatic send is lost:** for any sequence of failures, syncs and restarts, every marked posting ends as requested,
  as `NotAReceiver` or as a refusal on the document, or has a waiting row. While the server runs, no event
  waits longer after its first failure than 24 hours, one pause and the minute to the next round, also when new events
  keep starting the pause. The only exception is a document the operator has answered about, as long as that cannot be
  recorded *(open points)*.
- **No stranger:** on a channel with a register no automatic send goes to a buyer whose country is unknown. On any channel
  no agent's send does, and the country in an e-invoice is never the company's own when the snapshot has another.
- **No request is left behind** (#925): once the send loop has started, every pending request has a row or has failed on the
  document, and no request is offered to a channel of another environment than the one it was asked in.
- **No blocking:** the subscriber delivers an event whose channel is unreachable once.
- **No e-invoice without its PDF** (#907): for any sequence of failed and successful renderings, outages and restarts, every
  file a channel gets comes with the PDF, and every request ends as sent or as failed within the longest wait.
- **No received message is lost:** for any sequence of listings, failures and restarts, every offered message is in the end
  recorded once, settled as a file we have, or set aside and in `e-invoice.mailbox-problems`; the window never starts
  after a pending offer.
- **No waste:** a done message is never downloaded again. A message is downloaded at most once a day after it was set
  aside, and at most 5 times before that or after a retry, not counting tries that were taken back or repeated after a
  crash.
- **The register** is always exactly the last accepted list. A failed sync changes nothing.
- **At most one connection request is pending** per company and channel; replay rebuilds the same state.
- **e-arve:** for random valid models `Parse(Serialize(m)) = m` on the fields of N70, now also accounts and quantities
  of credit notes; two serializations are identical; quantity × price − sum stays within rounding on every line.
- **`KMS15-4-1` appears in a file** exactly when a line's category reason is that code.

## Public signatures

```csharp
namespace NewDay.Modules.EInvoicing;

public static class EInvoiceEnvironments { public const string Local = "local", Test = "test", Live = "live"; }

public interface IEInvoiceChannel              // existing; new members with defaults
{
    string Environment => EInvoiceEnvironments.Local;
    bool ReportsStatus => true;
    string? DocumentId(EInvoiceDocumentIdRequest request) => null;
}
public sealed record EInvoiceDocumentIdRequest(EInvoiceChannelAccount Account, EInvoiceKind Kind, string DocumentType, string DocumentNo, int Attempt);

public interface IEInvoiceReceiverRegister
{
    Task<IReadOnlyList<string>> ListReceiversAsync(CancellationToken cancellationToken = default);
    string? NumberOf(EInvoiceParty buyer);     // the number the list would hold for this buyer, whose address has the country; null: cannot be reached. Pure
}

public interface IEInvoiceMailbox
{
    Task WaitToListAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;                                        // the connector's own pause, before the lease is renewed
    Task<IReadOnlyList<EInvoiceMailboxItem>> ListAsync(EInvoiceChannelAccount account, DateTimeOffset from, CancellationToken cancellationToken = default);
    Task<EInvoiceDownload> DownloadAsync(EInvoiceChannelAccount account, string messageId, CancellationToken cancellationToken = default);
}
public sealed record EInvoiceMailboxItem(string MessageId, DateTimeOffset? ReceivedAt);
public sealed record EInvoiceDownload(EInvoiceInboundMessage? Message, EInvoiceProblem? Error, bool NoAnswer = false);   // NoAnswer: a timeout or a server error, with Error set

public interface IEInvoiceOnboarding
{
    Task<EInvoiceConnectionResult> ConnectAsync(EInvoiceChannelAccount account, bool sendOnly, CancellationToken cancellationToken = default);
    Task<EInvoiceConnectionResult> DisconnectAsync(EInvoiceChannelAccount account, CancellationToken cancellationToken = default);
}
public sealed record EInvoiceConnectionResult(bool Accepted, string? Detail, EInvoiceProblem? Error, DateTimeOffset? ConfirmBy = null);

/// The channel answered and said no. Unreachable stays EInvoiceChannelUnavailableException, whose message is the cause that is kept.
public sealed class EInvoiceChannelRefusedException : Exception { public EInvoiceProblem Problem { get; } }
/// Thrown instead of a call during the one-minute pause; nothing was called.
public sealed class EInvoiceCallPausedException : Exception;
/// The register copy was never filled, so an automatic send cannot be decided. Its message has the last sync error.
public sealed class EInvoiceReceiversUnknownException : Exception;

public static class EInvoiceLiveGuard
{
    public const string AllowLiveKey = "EInvoicing:AllowLive";
    public static void Check(string channelEnvironment, bool allowLive, string hostEnvironment);
}

// EInvoiceChannelInfo gains:       public bool Onboards { get; init; }
// EInvoiceChannelInfo gains (#925): public string Environment { get; init; } = EInvoiceEnvironments.Local;
// EInvoiceSendRequested gains (#925): string? Environment = null                     (trailing; null on older requests)
// EInvoiceSendResult gains:        public string? Detail { get; init; }              Ok(...) gains a trailing string? detail = null
// EInvoiceSerializeContext gains:  string? DocumentId = null, bool? Test = null      (trailing)
// EInvoiceParseResult gains:       public ReadOnlyMemory<byte>? Pdf { get; init; }
// EInvoiceVatCode gains:           public string? ReasonCode { get; init; }
// EInvoiceVatCategory gains:       string? ReasonCode = null, string? Reason = null  (trailing)
// RecordEInvoiceSent and EInvoiceSent gain:       string? Environment = null, string? Detail = null       (trailing)
// OutboundEInvoiceAttempt and its view gain:      bool AlreadySent = false, string? Environment = null    (trailing; Detail exists)
// EInvoiceOutcomeKind gains:       Waiting
// EInvoiceBuildContext gains:      string? BuyerCountry = null                       (trailing; the snapshot's, used when two capital letters)
// NewDay.Modules.Documents (needs #503): SellerSnapshot and DocumentCompany gain: DocumentAddress? AddressParts = null (trailing)

// Commands
[ContractName("e-invoice.connect-channel")]    record ConnectEInvoiceChannel(Guid CommandId, bool SendOnly = false, string? Environment = null, string? RegistrationNumber = null);   // 24a, 24i
[ContractName("e-invoice.disconnect-channel")] record DisconnectEInvoiceChannel(Guid CommandId, string? Environment = null, string? RegistrationNumber = null);   // 24a, 24i
[ContractName("e-invoice.retry-message")]      record RetryEInvoiceMessage(Guid CommandId, Guid InboundId);
[ContractName("e-invoice.record-connection-result"), InternalCommand]
record RecordEInvoiceConnectionResult(Guid CommandId, string Channel, string Environment, bool Accepted, string? Detail, DateTimeOffset? ConfirmBy, string? Code, string? Message);
[ContractName("e-invoice.record-message-set-aside"), InternalCommand]
record RecordEInvoiceMessageSetAside(Guid CommandId, Guid InboundId, string Channel, string Environment, string MessageId, DateOnly OfferedOn, int Attempts, string Code, string Message);
// Emits nothing (Decision.None) when the message is received or settled, or set aside without a retry request since.
// Its CommandId is derived from the tenant, the set-aside stream and that stream's version.
[ContractName("e-invoice.record-message-settled"), InternalCommand]
record RecordEInvoiceMessageSettled(Guid CommandId, Guid InboundId);                    // a file we already have; nothing when it was never set aside

// Events: e-invoice.channel-connect-requested (Channel, SendOnly, Environment, RegistrationNumber), e-invoice.channel-disconnect-requested (Channel, Environment, RegistrationNumber),
// e-invoice.channel-connected (Channel, Environment, SendOnly, Detail, ConfirmBy), e-invoice.channel-disconnected (Channel, Environment, Detail),
// e-invoice.channel-connection-failed (Channel, Operation, Code, Message),
// e-invoice.message-set-aside (InboundId, Channel, Environment, MessageId, OfferedOn, Attempts, Code, Message),
// e-invoice.message-retry-requested (InboundId), e-invoice.message-settled (InboundId)
public enum EInvoiceConnectionOperation { Connect, Disconnect }
public sealed record EInvoiceConnectionState(string Channel, bool Connected, bool SendOnly, string? Environment, EInvoiceConnectionOperation? Pending, string? Detail, DateTimeOffset? ConfirmBy, EInvoiceProblem? Error, bool? PendingSendOnly = null, string? RegistrationNumber = null, string? PendingRegistrationNumber = null);
public sealed record EInvoiceSetAsideState(Guid InboundId, string Channel, string Environment, string MessageId, DateOnly OfferedOn, int Attempts, EInvoiceProblem Error, bool RetryRequested, bool Settled);
// Streams: EInvoicingStreams.Connection(company, channel) = e-invoicing.connection/{company:D}:{channel}
//          EInvoicingStreams.SetAside(company, inboundId) = e-invoicing.set-aside/{company:D}:{inboundId:D}
// InboundId is the id the message gets when it is received (N37). MessageId is the channel's own, without "test:".

// Operational stores, each in memory and on PostgreSQL
public sealed record EInvoiceWaiting(TenantId Tenant, StreamId Stream, long Version, DateTimeOffset FirstFailureAt, DateTimeOffset NextAt, int Failures, string LastError, string Environment = EInvoiceEnvironments.Local, bool Answered = false);   // Environment (review): the channel's, when the row was made; Answered (open points): the operator has answered, and that could not be recorded
public interface IEInvoiceWaitStore
{
    Task<IReadOnlyList<EInvoiceWaiting>> ListAsync(TenantId tenant, CancellationToken cancellationToken = default);                   // the earliest NextAt first
    Task<EInvoiceWaiting?> FindAsync(TenantId tenant, StreamId stream, long version, CancellationToken cancellationToken = default);   // the row of one event (open points)
    Task AddAsync(EInvoiceWaiting row, CancellationToken cancellationToken = default);                                                // an event that has a row already: nothing changes (22 Dec), but Answered is added
    Task SaveAsync(EInvoiceWaiting row, CancellationToken cancellationToken = default);                                               // an existing row keeps its Environment, stays Answered, and keeps its FirstFailureAt unless the new one is earlier
    Task RemoveAsync(TenantId tenant, StreamId stream, long version, CancellationToken cancellationToken = default);
}
public sealed class EInvoiceDeliveries(EInvoiceOutboundWorker worker, IStreamLog log, TenantId tenant, IEInvoiceWaitStore waiting, EInvoiceRetries retries, TimeProvider time)
{
    public static readonly TimeSpan GiveUpAfter = TimeSpan.FromHours(24);
    public static readonly TimeSpan CallPause = TimeSpan.FromMinutes(1);                                                              // after an unreachable answer
    public static TimeSpan Pause(int failures);                                                                                       // 1, 2, 4, 8, 15, 15, … minutes
    public Task<EInvoiceOutcome> HandleAsync(RecordedEvent recorded, CancellationToken cancellationToken = default);                  // an event from the log; a failure that is not "unreachable" is thrown on as EInvoiceRetries does
    public Task<IReadOnlyList<EInvoiceOutcome>> RetryDueAsync(CancellationToken cancellationToken = default);                         // one round
    public Task<IReadOnlyList<EInvoiceOutcome>> RecoverAsync(CancellationToken cancellationToken = default);                          // decision 11a (#925), at the start of the send loop: Waiting for a request that got a row, Failed for an older one
}
// EInvoiceRetries no longer counts EInvoiceChannelUnavailableException, EInvoiceCallPausedException and EInvoiceReceiversUnknownException: it lets them through.
/// The pause after an unreachable answer, per channel code, in memory, shared by the workers of one server process.
public sealed class EInvoiceCallPause(TimeProvider time)
{
    public void Start(string channel);
    public bool IsOn(string channel);
}
// EInvoiceWorkerOptions gains (review): TimeSpan? CallTimeout = null   (trailing; the default is 3 minutes)

public sealed record EInvoiceMailboxKey(TenantId Tenant, CompanyId Company, string Channel, string Environment);
public sealed record EInvoiceOffer(string MessageId, DateTimeOffset? ReceivedAt, DateTimeOffset FirstSeenAt, DateTimeOffset? LastTriedAt, int Attempts, bool Done, string? ErrorCode, string? ErrorMessage);
public sealed record EInvoiceMailboxStatus(DateTimeOffset? LastPollAt, string? ErrorCode, string? ErrorMessage);
public interface IEInvoiceMailboxStore
{
    Task<IReadOnlyList<EInvoiceOffer>> OffersAsync(EInvoiceMailboxKey key, CancellationToken cancellationToken = default);
    Task AddOffersAsync(EInvoiceMailboxKey key, IReadOnlyList<EInvoiceMailboxItem> items, DateTimeOffset seenAt, CancellationToken cancellationToken = default); // keeps existing rows; ReceivedAt = the earlier of the given date and seenAt
    Task CountAttemptAsync(EInvoiceMailboxKey key, string messageId, DateTimeOffset at, CancellationToken cancellationToken = default);                      // +1, LastTriedAt = at
    Task TakeBackAttemptAsync(EInvoiceMailboxKey key, string messageId, CancellationToken cancellationToken = default);                                      // −1, LastTriedAt stays
    Task FailAsync(EInvoiceMailboxKey key, string messageId, EInvoiceProblem error, CancellationToken cancellationToken = default);
    Task CompleteAsync(EInvoiceMailboxKey key, string messageId, CancellationToken cancellationToken = default);
    Task ResetAsync(EInvoiceMailboxKey key, string messageId, CancellationToken cancellationToken = default);                                                // 0 attempts
    Task RecordPollAsync(EInvoiceMailboxKey key, DateTimeOffset at, EInvoiceProblem? error, CancellationToken cancellationToken = default);
    Task<EInvoiceMailboxStatus?> StatusAsync(EInvoiceMailboxKey key, CancellationToken cancellationToken = default);
}
public static class EInvoiceReceiveWindow
{
    public const int MaxAttempts = 5;
    public static DateTimeOffset From(DateTimeOffset now, IReadOnlyList<EInvoiceOffer> offers);
}

public sealed record EInvoiceRegisterStatus(DateTimeOffset? LastSuccessAt, DateTimeOffset? LastAttemptAt, int Count, string? ErrorCode, string? ErrorMessage);
public interface IEInvoiceReceiverStore
{
    Task<bool> ContainsAsync(string channel, string environment, string registrationNumber, CancellationToken cancellationToken = default);
    Task<EInvoiceRegisterStatus> StatusAsync(string channel, string environment, CancellationToken cancellationToken = default);
    Task ReplaceAsync(string channel, string environment, IReadOnlyCollection<string> registrationNumbers, DateTimeOffset at, CancellationToken cancellationToken = default);
    Task RecordFailureAsync(string channel, string environment, EInvoiceProblem error, DateTimeOffset at, CancellationToken cancellationToken = default);
    Task<IAsyncDisposable?> TryLockAsync(string channel, string environment, CancellationToken cancellationToken = default);              // null: another holds it
}
public enum EInvoiceRegisterSyncKind { Completed, Failed, AlreadyRunning }
public sealed record EInvoiceRegisterSyncOutcome(EInvoiceRegisterSyncKind Kind, int Count, EInvoiceProblem? Error);
public sealed class EInvoiceRegisterSync(IEInvoiceReceiverStore store, TimeProvider time, int? smallestRegister = null)
{
    public const string SmallestRegisterKey = "EInvoicing:SmallestRegister";
    public const int LongestList = 2_000_000;                                                                                          // (open points)
    public TimeSpan ListTimeout { get; init; } = TimeSpan.FromMinutes(10);                                                            // (open points)
    public Task<EInvoiceRegisterSyncOutcome> RunAsync(IEInvoiceChannel channel, CancellationToken cancellationToken = default);
    public static bool IsDue(EInvoiceRegisterStatus status, DateTimeOffset now, TimeOnly syncAt);
}
// EInvoiceOutboundWorker gains a trailing IEInvoiceReceiverStore? receivers = null, EInvoiceCallPause? pause = null (null: never paused); EInvoiceInboundWorker a trailing IEInvoiceMailboxStore? mailbox = null.
// Without a store they use an in-memory one.
```

### New error codes

| Code | en | et |
| --- | --- | --- |
| `e-invoice.buyer-country-missing` | The customer has no country, and the registration number may belong to a company in another country. Check who the customer is before you send it yourself. | Kliendil puudub riik ja registrikood võib kuuluda mõne teise riigi ettevõttele. Kontrolli enne ise saatmist, kes klient on. |
| `e-invoice.connection-not-needed` | This channel needs no connection. | See kanal ei vaja ühendamist. |
| `e-invoice.connection-pending` | A connection request is still pending. | Ühendamise taotlus on veel pooleli. |
| `e-invoice.connection-not-pending` | No connection request is pending. | Ühtegi ühendamise taotlust pole pooleli. |
| `e-invoice.message-not-available` | The channel did not deliver the message's file. | Kanal ei väljastanud sõnumi faili. |
| `e-invoice.message-not-set-aside` | No message with this id is set aside. | Selle tunnusega kõrvale pandud sõnumit ei ole. |
| `e-invoice.message-not-received` | An e-invoice offered on {date} could not be fetched from the operator. | {date} pakutud e-arvet ei õnnestunud operaatorilt kätte saada. |
| `e-invoice.receiver-check-unavailable` | The operator's receiver list could not be read for 24 hours, so the invoice was not sent automatically. | Operaatori vastuvõtjate nimekirja ei saanud 24 tunni jooksul lugeda, seetõttu arvet automaatselt ei saadetud. |
| `e-invoice.register-empty` | The channel's receiver list was empty; the earlier list is kept. | Kanali vastuvõtjate nimekiri oli tühi; varasem nimekiri jäi alles. |
| `e-invoice.register-incomplete` | The channel's receiver list was less than half of the earlier one; the earlier list is kept. | Kanali vastuvõtjate nimekiri oli alla poole varasemast; varasem nimekiri jäi alles. |
| `e-invoice.register-not-stored` *(open points)* | The channel's receiver list could not be stored; the earlier list is kept. | Kanali vastuvõtjate nimekirja ei saanud salvestada; varasem nimekiri jäi alles. |

`e-invoice.message-not-received` appears only as a warning at period close. `e-invoice.buyer-country-missing` is the reason
of a refused automatic send and a command warning; it has no arguments and gets its row in `ShippedWarnings`.

## Existing data and tests

- **Database.** Five new tables in `e_invoicing`, created by the same migration as `poll_lease`: `receiver`,
  `receiver_sync`, `mailbox`, `mailbox_message`, `send_wait`. Nothing is altered or filled. The application role gets the
  schema's usual grants. *(22 Dec: `receiver`, `receiver_sync` and `send_wait` come with decisions 1 to 14, the two of the
  mailbox with the next increment. The start check with migration off covers them, `migration-off.md` decision 5: a server
  that may not create tables does not start until `migrate` has run.)*
- **Events.** New members are trailing and optional. Stored models read with null. A send already requested keeps its
  model; one that was not yet serialized at the upgrade writes an outside-scope line with `VATEX-EU-O` instead of
  `KMS15-4-1`. Automatic sends that were dropped before the upgrade are not found again.
  An e-invoice requested before the upgrade keeps the buyer's country it was built with.
- **Received e-invoices** keep their ids. After a company moves to a mailbox channel, the first poll covers 30 days;
  what is known already is recognized by its id and not recorded again.
- **Approved tests that change on purpose:** N8 (accounts on the credit note); N23 (the event names the environment
  `local`); N27 (an unreachable channel is
  given up after 24 hours, not after 5 deliveries; its test calls the worker directly and keeps its shape); N66 and N67 (the fields
  of decision 33, negative quantities); N68a (`Currency` in the block, and models without a reason code); the credit note
  fixture in `EArveFixtures`; the optional schema test (now the whole file); Peppol credit note output (it gains the
  payment account); and the tests that pin the e-invoicing contracts, scopes and the host's tables.
  `LocalOperatorRegistrationTests` gains the case of ES8. E-invoice
  tests whose customer has a country that differs from the VAT prefix's or the company's expect that country.
- **Must not change:** N37–N48, N80–N123, `PoisonTests` (except the one about a PDF that never comes, #907) and the `LocalOperatorChannel` tests.
- **Documentation:** `Modules.EInvoicing.md`, `Modules.Documents.md`, `Localization.EE.md`, `Host.md`, `Server.md`, and
  the generated reference.

## Not in this change

- An operator's connection, its credentials and its settings. Each operator gets a spec of its own.
- Any change to `infra/`, except its README, which says that no e-invoice may be pending when a database moves.
  `EInvoicing:AllowLive` is set for the live server only when Villem says so.
- Region in addresses.
- Units and item numbers on invoice lines: our sales lines have neither, so the file cannot carry them.
- Fetching the official schema in CI (the open half of #339).

## Open points

1. **Negative quantities on credit notes** (decision 31) follow from the arithmetic, not from a written rule. Check with
   the operator's test service before going live, together with slice-3 open question 6.
2. **The missing address** (decision 25): Villem may prefer a warning when an e-invoice goes out without the buyer's
   address in the file.

## Amendment, 22 Dec 2026: a hoster's own channel, and files from other senders

### For Villem

**Status.** Approved, 22 Dec 2026 (#818); not built yet. It adds decisions 35 to 49 and scenarios ES100 to ES154, and
changes three lines above: the payee's name in the table of cut texts, ES76, and one point of "Not in this change".

1. **Whoever runs a server can build it with a channel of their own.** This repository contains no operator's connection.
   It builds, runs and is tested without one. A hoster writes a small program that starts our server and adds its own
   module. Our hosted service does this too: the connection to its operator is in a private repository (your decision of
   22 Dec 2026).
2. **A server that is meant to have a connection does not start without it.** Otherwise a wrong build would start normally,
   fail every e-invoice and receive nothing. The setting is off unless a hoster turns it on. **It protects our live server
   only after `infra/` is changed to carry it,** which is a separate change.
3. **New Day reads more of the e-invoices other companies send:** discounts, missing totals, credit notes written with
   positive amounts, a PDF inside the file.
   - When a fact is missing or contradicts the rest of the file, the invoice is still read, but it is marked as needing
     attention and says which field. The one exception is a missing country, which is read as Estonia (decision 47).
   - A unit price may be calculated from the line's amount and quantity. The amount itself is never calculated from them.
4. **The payee's name in the file is cut to 70 characters,** not 100, because a euro bank transfer (SEPA) carries no more.

What you should know:

- **A module added this way is trusted code with all the server's rights,** like our own modules. It is part of the build.
  A running server never loads code from a folder. Partners' plugins stay in the WebAssembly sandbox.
- **Another hoster's module falls under the AGPL.** A hoster who offers the server to others over a network must offer them
  the module's source as well. We can keep ours private because we hold the rights to the code, contributions included
  through the contributor agreement. Changing this for others would be a licence decision and is not proposed here. This is
  our reading, not legal advice.

### Decisions: a hoster's own channel

35. **Modules are added in code, when the server is built.** `ServerApp.Build` and the new `ServerApp.RunAsync` take a list
    of additional modules. They come after the shipped ones, in the given order, and are ordinary modules: the same hooks,
    the same checks at start, listed under *System and modules* with their own version. A channel comes from a module that
    implements `IHostedModule` and registers its `IEInvoiceChannel` in `AddServices`. It can connect a channel a country
    pack already describes, or describe a new one through `IEInvoiceProviderSource`.
    - **Rejected:** loading assemblies from a folder or a setting at start. What runs would no longer be what was built and
      reviewed, and whoever can write to the folder could run code in the server.
    - **Rejected:** a conditional package reference in this repository. The public build would name a package that others
      cannot get.
    - **Rejected for now:** a separate process over HTTP. It would need remote versions of four interfaces, with
      authentication and time limits. `IEInvoiceChannel` leaves that way open.
36. **`RunAsync` is everything the server's program does,** `migrate` included, so a hoster's own program is one line and
    its image takes the same arguments as ours. `Program.cs` only calls it. `migrate` does not call the additional
    modules' `AddServices`: the migration job has neither the channel's settings nor its secret.
37. **`EInvoicing:RequiredChannels`** is a list of channel codes separated by commas.
    - **At start,** before any hosted service starts: the server does not start unless every code in it has a registered
      connection that counts. The error names the setting, the missing codes, and the environment of a connection that does
      not count.
    - **What counts:** a connection whose environment is `local` never does, because it delivers nothing. When
      `EInvoicing:AllowLive` is `true` only `live` counts: a live server connected to a test service delivers nothing
      either. Otherwise `test` counts too.
    - **Before migrating:** `migrate` refuses, before it connects to the database, unless a module names the code in
      `IEInvoiceChannelModule.ConnectsChannels`. This says only that the build contains the connection, not that it is
      configured, so it needs no secret. Without it a wrong image could change the database's schema before the start check
      stops it.
    - **Not set, or empty:** nothing is checked. A value with separators but no code (" , ") stops both, and so does the
      setting written as sub-keys (`EInvoicing:RequiredChannels:0`), so that a mistake is never taken for "no check".
    - **Every start logs** the required codes, or that there are none, and the connected channels with their environments.
    - **Where it must be set:** in the deployment's template, for the server **and** for the migration job. `migrate` reads
      only environment variables and the command line, not the settings files. A value set by hand on a running server is
      lost at the next `infra/live/deploy.sh`, and the check with it. The templates in `infra/` do not have the setting yet;
      until they do, nothing protects the live server.
38. **A channel module should store no events of its own.** The kernel refuses to read a stored event that no installed
    module registers. So a server built without the module would fail on that event. A module that only connects a channel
    can be added and removed freely, and does not change the contracts. This is advice for hosters in
    `docs/system/components/Server.md`, not a check.

### Decisions: reading files from other senders

**Sources.** The published Estonian e-invoice standard, on the page of the Estonian Association of Information Technology
and Telecommunications (ITL), <https://itl.ee/e-arve-kirjeldus/> (opened 22 Dec 2026):

- "the schema": [e-invoice_ver1.2.EN.xsd](https://wp.itl.ee/files/IoB/uued/e-invoice_ver1.2.EN.xsd), 28 Aug 2018;
- "the description": [Description of Estonian e-invoice, version 1.2](https://wp.itl.ee/files/Estonian_e-invoice_description_ver1.2_eng.pdf),
  1 Dec 2013, and its [draft for version 1.2.EN](https://wp.itl.ee/files/IoB/uued/Estonian_e-invoice_description_ver1.2.EN_eng.pdf),
  28 Aug 2018;
- "the EN binding": [Syntax binding for EE e-invoice v1.2.EN and EN](https://wp.itl.ee/files/IoB/uued/E-invoicing%20-%20syntax%20binding%20for%20EE%20and%20EN.pdf),
  August 2018.

Also EN 16931 and Peppol BIS Billing 3.0. Where a rule goes beyond them, the reason is tolerance: other companies' programs
write the file, and an invoice that can be read should not have to be typed in.

**A rule never hides a difference.** Where New Day fills in a fact the file does not have, or sets aside one that
contradicts the rest, the invoice is still read, but it gets a problem on that field and needs attention. Below, "a problem
on" a field means this: `e-invoice.field-invalid` with the field, beside the invoice.

- A value that follows from other values in the file, or stands in a second place there, is not filled in. It gets no
  problem.
- A value that is there but malformed (not a number, over the limit) stops the reading, as today.
- An element that is empty or has only spaces counts as missing.
- The business rules of slice 3 still run on what was read.

39. **Elements are matched by their local name,** the root included. The schema has no target namespace, but a sender may
    declare one. *Tolerance.*
40. **A line's net amount** is the first of these that the line has, rounded to 2 decimals, half away from zero:
    1. `VAT/SumBeforeVAT`;
    2. `ItemSum`, when every `Addition` has an `AddSum`: `DSC` additions bring it towards 0 and `CHR` additions away from 0,
       both by the absolute value of `AddSum`. So −100 with a discount of 10 is −90;
    3. `ItemTotal` minus `VAT/VATSum`, or `ItemTotal` when the line has no `VAT`.

    *The schema makes all of them optional. The first two, in this order, are the EN binding's rule for the line's net amount
    (BT-131). The description says that `ItemSum` is without taxes and discount. It writes a discount's `AddSum` as a
    negative number, and the EN binding's example as a positive one, so its sign says nothing.* Today `ItemSum` is always
    taken, so a discount is lost.
    - **None of the three gives an amount** (also an `Addition` without `AddSum` on a line without `ItemTotal`): the amount
      and the price are 0, with a problem on the line's `netAmount` only.
    - **No problem** when the line has only a description and the other lines add up to the file's total without VAT:
      `TotalSum` minus `TotalVATSum`, plus the document's discounts, minus its charges. It is a line of text.
    - A line without `VAT` whose amount is 0 takes the VAT category and rate of the file's first VAT block. Otherwise a line
      of text would break BR-Z-08.
    - `InvoiceSum` and a VAT block's `SumBeforeVAT` are rounded in the same way. *The schema allows them four decimals, EN
      16931 two.*
41. **A line's quantity and price.** The net amount always wins. "Fits" means that |quantity| × price, rounded to 2
    decimals, is the net amount without its sign.
    1. The quantity is `ItemAmount`, and 1 when it is missing. A 0 becomes 1, with a problem on `quantity` when the line has
       an amount.
    2. The price is `ItemPrice` without its sign, when it fits.
    3. Otherwise the price is the net amount divided by the quantity, rounded to 6 decimals, when that fits and is within the
       limit for amounts.
    4. Otherwise the quantity is 1, with the line's sign, and the price is the net amount. A line with more than one
       `ItemDetailInfo` (day and night electricity, for example) is always read this way, because our line has one price.

    **A given price that contradicts the amount** gets a problem on `netPrice`, on a line without an `Addition`. It
    contradicts when quantity (from step 1) × price, summed over the line's `ItemDetailInfo` elements, differs from the net
    amount by more than rounding can explain: 0.005, plus 0.00005 × (|quantity| + price) for each element. *The schema gives
    quantity and price four decimals at most, so a sender cannot write a price of 0.081037.*

    A calculated price gets no problem, and neither does a quantity of 1 for a missing one or from step 4. The amount is the
    file's own, "one at this amount" claims nothing more, and the stored file keeps what the sender wrote. *Quantity
    and price are optional in the schema. In the description's example `ItemPrice` is the price before the discount, so with
    an `Addition` it need not fit.*
42. **A line that goes against the document keeps its sign on the quantity,** and the price is never negative. This extends
    decision 31 to invoices. A line whose amount is 0 has a positive quantity. *EN 16931, rule BR-27: the net price shall not
    be negative.*
43. **Discounts and charges on the whole document** (`InvoiceSumGroup/Addition`): `addCode` `CHR` is a charge and anything
    else an allowance, both as absolute amounts. The total without VAT is then `TotalSum` minus `TotalVATSum`. *The schema
    knows only `DSC` and `CHR`.*
    - One without an `AddSum` counts as 0, with a problem on `invoice.totals.allowanceTotal` or `chargeTotal`.
    - Such an invoice still needs attention, because a VAT block does not equal its lines. The rule is named by the block's
      VAT category: BR-S-08, BR-Z-08, BR-E-08 and so on. It cannot be linked to a purchase invoice either (slice 3, "Not in
      this slice"). `Rounding` is not read.
44. **In a file with an `Addition`, on a line or on the document, the line total is the sum of the lines' net amounts** when
    `InvoiceSum` is missing, equals that sum, or equals the sum of the `ItemSum` values (for a line without one, its net
    amount). Any other `InvoiceSum` is kept, and BR-CO-10 reports the difference. *The description defines `InvoiceSum` as
    the total of the `ItemSum` values, which are before the discount. The EN binding makes it the sum of the lines' net
    amounts (BT-106). So a sender can follow either.* In a file without an `Addition`, `InvoiceSum` is read as today.
45. **A credit note's signs are turned only when its `TotalSum` is negative.** Without a `TotalSum` the sum of the lines
    decides. When it is 0 nothing is turned. *The description asks only that a credit note's `TotalToPay` is 0.00; it does
    not say which sign the other amounts have.* Today positive amounts are read as a negative credit note.
46. **The currency,** in capitals, is `InvoiceSumGroup/Currency`, else `PaymentInfo/Currency`. With neither it stays empty
    and BR-05 reports it. It is never assumed to be EUR. *The first is optional in the schema.*
47. **The same fact in a second place:**
    - The seller's number is `SellerParty/RegNumber`, else `Invoice/@sellerRegnumber`. *The schema has both.*
    - The payment reference is `PaymentInfo/PaymentRefId`, else `InvoiceInformation/PaymentReferenceNumber`. *The description
      says they are the same.*
    - When these, or the two currencies, are both there and differ (spaces and capitals aside), the first is read, with a
      problem on its field.
    - **The country** is `Country` in capitals when it is two letters, and EE when it is "Eesti" or "Estonia". With any
      other text it is the VAT number's prefix, `EL` as GR; `EE` does not count there, because the text names something else.
      A country that is still unknown stays empty, and BR-09 or BR-11 reports it. *The schema allows any text, and the
      description's own example is "Eesti".*
    - **Without a `Country`** it is the VAT number's prefix, else EE as today. This is the one fact filled in without a
      problem: the element is optional, the format is Estonia's own, and a problem would mark ordinary domestic invoices.
48. **Missing totals do not make a file unreadable.**
    - `InvoiceSum`: the sum of the lines. `TotalVATSum`: the sum of the VAT blocks, else of the lines' VAT. `TotalSum`: the
      sum of the lines, minus allowances, plus charges, plus VAT. *The first two are optional in the schema; for the third,
      tolerance.*
    - When `TotalSum` was calculated, nothing counts as paid before. So a different `TotalToPay` on an invoice breaks
      BR-CO-16. And unless an invoice's `TotalToPay` equals it, there is a problem on `invoice.totals.taxInclusive`: nothing
      in the file confirms the total. A credit note's `TotalToPay` is 0.00, so it never does.
    - `InvoiceSumGroup` may be missing altogether. A file without VAT blocks needs attention (BR-CO-18). With two
      `InvoiceSumGroup` the first is read, as today.
    - Calculated totals and net amounts keep the limits that read ones have. Over the limit they stop the reading.
49. **The PDF inside a file** (decision 23) is the first attachment whose content starts with `%PDF-`: in e-arve
    `AttachmentFile/FileBase64`, in Peppol UBL
    `AdditionalDocumentReference/Attachment/EmbeddedDocumentBinaryObject` with `mimeCode` `application/pdf`. Bad base64 is
    ignored and the invoice is still read. *The description calls `AttachmentFile` a PDF. Peppol BIS allows several
    attachments of several types.*

**The payee's name** (decision 32). `PayToName` is cut to 70 characters. *It is the name the buyer pays to, and a SEPA credit
transfer limits the beneficiary's name to 70: European Payments Council, EPC132-08, SEPA Credit Transfer
Customer-to-PSP Implementation Guidelines 2025 version 1.0, item 2.117
(<https://www.europeanpaymentscouncil.eu/sites/default/files/kb/file/2024-11/EPC132-08%20SCT%20C2PSP%20IG%202025%20V1.0.pdf>).*
The seller's own name in `SellerParty` keeps its 100.

### Scenarios

**Toy module:** a module in the test project that implements `IHostedModule`, `IEInvoiceProviderSource` and
`IEInvoiceChannelModule`. It brings the format `test-json`, and describes and connects a mailbox channel `toy` (environment
`test` unless a row says otherwise). It registers no commands and no events. It needs the setting `Toy:Key` and stops the
start without it. The host environment is Staging, with the settings any start there needs.

#### 9. A hoster's own channel

| # | Given | When | Then |
| --- | --- | --- | --- |
| ES100 | Staging; no additional modules: null; an empty list | `ServerApp.Build` | The modules are `Distribution.Modules()`, in that order; the served contracts are the checked-in ones |
| ES101 | The toy module added; e-invoicing set up with `toy` and its `test-json` | A person posts and sends SI-1; the toy mailbox offers D1 as `test-json`; the worker runs | SI-1 was sent through `toy`; D1 is received with channel `toy` |
| ES102 | The toy module added | Build; `GET /system/modules` | It is after every shipped module; its `AddServices` ran once; it is listed with its own version; the contracts are byte for byte those of ES100 |
| ES103 | An additional module named like a shipped one | `Build` | The start fails as today: the module is installed twice |
| ES104 | `RunAsync(["migrate", …])` with the toy module and no `Toy:Key`; an empty database | Run | Migrated as today; the toy module's `AddServices` was not called; no server started |
| ES105 | `RunAsync(["migrate", …])` without additional modules: all settings right; no `ConnectionStrings:newday`; `Database:AppRole` without `Secrets:db-app-password`; a `Migrate:KeysConnectionString` that names no user; one that signs in as `Database:AppRole` | Run | The same database as `NewDay.Server migrate` makes today; each of the others refused with today's error |
| ES106 | `EInvoicing:RequiredChannels` `toy`; without the toy module; with it and its `Toy:Key` | Start | The start fails and names the setting and `toy`; starts |
| ES107 | `EInvoicing:RequiredChannels` `ee-operator`, only the local operator registered | Start | The start fails: a connection with environment `local` does not count |
| ES108 | `EInvoicing:RequiredChannels` " toy , other ", the toy module added | Start | The start fails and names `other` only |
| ES109 | ES106's setting; without the toy module; with it and no `Toy:Key` | `RunAsync(["migrate", …])` | Refused before the database is contacted, naming the setting and `toy`; migrated |
| ES110 | `EInvoicing:RequiredChannels:0` `toy` | Start; `migrate` | Both refuse and say how the setting is written |
| ES111 | `EInvoicing:RequiredChannels` left out; empty | Start; `migrate` | No check, as today |
| ES112 | `EInvoicing:RequiredChannels` " , " | Start; `migrate` | Both refuse and name the setting |
| ES113 | `EInvoicing:RequiredChannels` `toy`, `EInvoicing:AllowLive` true; the toy channel is `test`; it is `live` | Start | The start fails and names `toy` and `test`; starts |
| ES114 | The toy module added; `EInvoicing:RequiredChannels` `toy`; left out | Start | The log has the required codes (`toy`; none) and the connected channel `toy` with `test` |
| ES115 | ES113's first case; the toy module also registers a hosted service | Start | The hosted service was never started, and no channel was called |

#### 10. Reading files from other senders

D1 is the e-arve fixture of N69: lines 300 and 40, VAT 24% 81.60, total 421.60. A row that speaks of one line means a file
like D1 with only that line and totals that agree with it. "No problem" means that the parser reports none.

| # | Given | When | Then |
| --- | --- | --- | --- |
| ES120 | D1 with a default namespace; with a prefix on every element; with `Header/Version` 1.1 | Recognize, parse | The model of D1 |
| ES121 | A line with quantity 2, price 50, `ItemSum` 100, `Addition` DSC −10, `SumBeforeVAT` 90; `InvoiceSum` 100; 90; left out; 1000 | Parse; validate | Net 90, quantity 2, price 45, no problem. The line total is 90 three times; then 1000, with BR-CO-10 among the broken rules |
| ES122 | ES121's line without `SumBeforeVAT`; the same with DSC written 10; with neither `SumBeforeVAT` nor `ItemSum`, but `ItemTotal` 111.60 and `VATSum` 21.60; with an `Addition` that has only `AddRate`, `ItemSum` 100, `ItemTotal` 111.60 and `VATSum` 21.60 | Parse | Net 90 each time, no problem |
| ES123 | Net 100: quantity 3 and no price; no quantity and no price; quantity 0 and no price | Parse | Price 33.333333; quantity 1 and price 100; the same with a problem on `invoice.lines[0].quantity` |
| ES124 | An invoice line with net −20, quantity 1, price 20; one with net −20, quantity −1, price 20 | Parse | Both: quantity −1, price 20, net −20, no problem |
| ES125 | Lines 100, document `Addition` DSC −10, one VAT block of 90 at 24%, `TotalVATSum` 21.60, `TotalSum` 111.60 | Parse; receive | Line total 100, allowance 10, without VAT 90, with VAT 111.60; BR-CO-13 holds. Received as `needs-attention` with BR-S-08 |
| ES126 | ES125 with `CHR` 10, a VAT block of 110, `TotalVATSum` 26.40, `TotalSum` 136.40 | Parse | Charge 10, without VAT 110; BR-CO-13 holds |
| ES127 | D1 with `InvoiceSum` 1.00 more than its lines and no `Addition` | Receive | `needs-attention`, BR-CO-10 among the broken rules, as today |
| ES128 | One credit note written with positive amounts, one with negative amounts | Parse | The same model |
| ES129 | A credit note with lines 100 and −100 and `TotalSum` 0 | Parse | Lines 100 and −100, total 0 |
| ES130 | ES128's two credit notes without `TotalSum` | Parse | The model of ES128, with a problem on `invoice.totals.taxInclusive` |
| ES131 | No currency in `InvoiceSumGroup` and "usd" in `PaymentInfo`; in neither; EUR in the first and USD in the second | Parse; receive | USD; empty, `needs-attention` with BR-05; EUR with a problem on `invoice.currency` |
| ES132 | No `SellerParty/RegNumber`, `@sellerRegnumber` 10000002; no `PaymentRefId`, `PaymentReferenceNumber` 13 | Parse; poll | 10000002, so vendor V is found; 13 |
| ES133 | `Country` "ee"; "Eesti"; "Latvija" with VAT number LV40000000001; "Greece" with EL123456789; "Soome" with EE100000002; "Soome" without a VAT number; no `Country` and no VAT number | Parse; validate | EE; EE; LV; GR; empty; empty; EE without a problem. An empty one breaks BR-09 (seller) or BR-11 (buyer) |
| ES134 | D1 without `InvoiceSum`; without `TotalVATSum`; without `TotalSum` | Parse | The model of D1 each time, no problem: `TotalToPay` 421.60 confirms the last one |
| ES135 | D1 without `InvoiceSumGroup`; with `TotalSum` "4x1" | Parse; receive | The totals from the lines, a problem on `invoice.totals.taxInclusive`, `needs-attention` with BR-CO-18 among the broken rules; `e-invoice.field-invalid` (BT-112) and no invoice, as today |
| ES136 | An attached PDF; an attached PNG and then a PDF; broken base64 | Parse | `Pdf` is the PDF; the PDF; null, and the invoice is read |
| ES137 | The Peppol fixture with an embedded PDF; with a spreadsheet and then a PDF; with `mimeCode` `application/pdf` on content that is not a PDF | Parse | The PDF; the PDF; null, and the invoice is read |
| ES138 | A seller's name of 90 characters | Serialize e-arve | `PayToName` has 70 characters, `SellerParty/Name` all 90 |
| ES139 | Net 100 with quantity 0.0000000001 and no price; net 100 with quantity and price 10^15; `ItemSum` 10^15 with a `CHR` of 1 and no `SumBeforeVAT` | Parse | No exception. Price 10^12; quantity 1 and price 100, with a problem on `netPrice`; `e-invoice.field-invalid` on `invoice.lines[0].netAmount` and no invoice |
| ES140 | No `Addition`; quantity 2, price 100, net 300 | Parse; receive | Net 300, quantity 2, price 150, a problem on `invoice.lines[0].netPrice`; `needs-attention` |
| ES141 | Two `ItemDetailInfo`, 100 × 0.15 and 50 × 0.08 (day and night electricity): net 19; net 25 | Parse | Quantity 1 and price 19, no problem; quantity 1 and price 25, a problem on `netPrice` |
| ES142 | 1234 pieces, net 100: no price; price 0.0810 | Parse | Quantity 1234 and price 0.081037 both times, no problem |
| ES143 | 1,000,000 pieces, net 1000.01, no price; the same line with net −1000.01 | Parse | Quantity 1 and price 1000.01; quantity −1 and price 1000.01; no problem |
| ES144 | D1 without `TotalSum`, `TotalToPay` 400; with neither | Parse; receive | Total 421.60, paid before 0, and a problem on `invoice.totals.taxInclusive` both times. To pay 400 with BR-CO-16; to pay 421.60 |
| ES145 | D1 and a third line: only the description "Order 17"; the same with `ItemAmount` 1; only the description, and D1's second line left out | Parse; validate | Amount 0, price 0, quantity 1, 24% each time. The first has no problem and breaks no rule. The other two have a problem on that line's `netAmount` |
| ES146 | A line with `ItemSum` 100 and an `Addition` with only `AddRate`, no `SumBeforeVAT` and no `ItemTotal` | Parse | Amount 0 with a problem on `netAmount`, and none on `netPrice` |
| ES147 | Lines 100 at 24% and 100 at 9%; document DSC −20; VAT blocks 90 (21.60) and 90 (8.10); `TotalVATSum` 29.70, `TotalSum` 209.70. The same with 0% instead of 9%: `TotalVATSum` 21.60, `TotalSum` 201.60 | Parse; receive | Line total 200, allowance 20, without VAT 180. BR-S-08 on both blocks; BR-S-08 on the first and BR-Z-08 on the second |
| ES148 | ES125 with only `AddRate` in the document's `Addition` | Parse; receive | Allowance 0 with a problem on `invoice.totals.allowanceTotal`; BR-CO-13 among the broken rules |
| ES149 | D1 with `<InvoiceSum/>`; with `<TotalVATSum> </TotalVATSum>`; with an empty `ItemPrice` | Parse | The model of D1 each time, no problem |
| ES150 | A credit note with line −100, DSC −10, VAT block −90, `TotalVATSum` −21.60, `TotalSum` −111.60; the same with every amount positive | Parse | The same model: line total 100, allowance 10, without VAT 90, with VAT 111.60 |
| ES151 | `AddSum` "ten" on the first line; in the document's DSC; in its CHR | Parse | `e-invoice.field-invalid` and no invoice, on `invoice.lines[0].netAmount`; `invoice.totals.allowanceTotal`; `invoice.totals.chargeTotal` |
| ES152 | Two `InvoiceSumGroup`, the second in another currency | Parse | The model with the first one's totals, as today |
| ES153 | `SumBeforeVAT` 10.005; −10.005; 33.3333 | Parse | 10.01; −10.01; 33.33 |
| ES154 | `SellerParty/RegNumber` 10000002 and `@sellerRegnumber` 10000003; "1000 0002" and 10000002; `PaymentRefId` 13 and `PaymentReferenceNumber` 26 | Parse | 10000002 with a problem on `invoice.seller.registrationNumber`; no problem; 13 with a problem on `invoice.paymentReference` |

### Invariants (property-tested)

- `Parse(Serialize(m)) = m` holds as stated above, for invoices and for credit notes whose total is above 0. A credit note
  of 0 has no sign to turn by.
- For any e-arve line that was read, |quantity| × price, rounded to 2 decimals, is the net amount without its sign. The
  price is not negative, the quantity is not 0, and a line whose amount is 0 has a positive quantity.
- No e-arve or UBL file, whatever its bytes, makes a parser throw.

### Public signatures

```csharp
namespace NewDay.Server;

public static class ServerApp
{
    public static WebApplication Build(string[] args, TimeProvider? timeProvider = null, IReadOnlyList<IModule>? additional = null);
    public static Task RunAsync(string[] args, IReadOnlyList<IModule>? additional = null);     // the server, or `migrate`
}

namespace NewDay.Modules.EInvoicing;

/// A module whose AddServices registers the connection of these channels when it is configured.
public interface IEInvoiceChannelModule { IReadOnlyList<string> ConnectsChannels { get; } }

public static class EInvoiceRequiredChannels
{
    public const string Key = "EInvoicing:RequiredChannels";
    /// Empty when not set or empty. InvalidOperationException for sub-keys, and for separators without a code.
    public static IReadOnlyList<string> From(IConfiguration configuration);
    public static void CheckBuild(IReadOnlyList<string> required, IReadOnlyList<IModule> modules);
    /// allowLive: only `live` connections count; otherwise `test` ones too. `local` never counts.
    public static void CheckStart(IReadOnlyList<string> required, IReadOnlyList<IEInvoiceChannel> channels, bool allowLive);
}
```

No new error codes: a failed check at start or in `migrate` is an `InvalidOperationException` in English, like the live
guard's. A problem beside an invoice uses `EInvoiceParseResult` as it is: it already has room for both.

### Existing tests, documentation, and what is left out

- **Tests that change on purpose:** a test that expects an e-arve file without `InvoiceSum` or `TotalSum`, or with an empty
  element, to be refused, if there is one (ES134, ES144 and ES149 replace it), and one that pins `PayToName` beyond 70
  characters. No other approved test should change.
- **Behaviour that changes:** `EArveFormat.Parse` can return an invoice together with problems. Today it returns one or the
  other. The worker and the receive commands already pass both on.
- **Documentation:** `Server.md` (a program of your own, step by step, and where the setting must be set),
  `Modules.EInvoicing.md`, `Localization.EE.md`, `Localization.EU.md`.
- **Not in this amendment:**
  - The scripts and templates in `infra/`. They need to build an image from a hoster's own Dockerfile, to pass it more
    settings and secrets, and to carry `EInvoicing:RequiredChannels` for the server and the migration job. That is a change
    of its own, and it has to come before the live server relies on the check.
  - A document VAT block without `SumBeforeVAT`. The schema allows it; it is refused as today.

## Amendment, 23 Dec 2026: a delivery is asked about only while it is open (#1028)

### For Villem

**Status.** Proposed, 23 Dec 2026 (#1028), and built with it. It adds decisions 50 to 56 and scenarios ES160 to ES174.
It changes open question 29 of `docs/specs/slice-3/e-invoicing.md` in two points: how often a delivery is asked about,
and that an e-invoice without a report is no longer asked about for ever.

1. **New Day asks the operator about a sent e-invoice less often as it gets older:** every few minutes in its first hour,
   then once an hour until it is a day old, then once a day. A delivery report starts the count again. Today it asks about
   every open e-invoice every few minutes, and to find them it reads every e-invoice the company ever sent, each time.
2. **An e-invoice with no delivery report 7 days after it was sent shows "Delivery not confirmed",** and New Day stops
   asking. Its line says what to do: ask the customer whether the invoice arrived, and if it did not, send it again with a
   reason. Today such an e-invoice stays "Sent" and is asked about for ever.
3. **A delivered or rejected e-invoice is still asked about for 30 days after its last change,** as today, so a later
   rejection by the customer still shows. After its first day it is asked about once a day.
4. **E-invoices sent before the upgrade follow the same rule, from their real dates.** One that has had no report for more
   than 7 days is asked about once more and then shows "Delivery not confirmed". Nothing has to be done by hand.

What you should know:

- **"Delivery not confirmed" does not say that the invoice did not arrive.** It says that the operator did not tell. It is
  a prompt to check with the customer.
- **With more than one server, an e-invoice may be asked about twice in an hour or a day,** because each server remembers
  only its own rounds. A server that has just started asks about every open e-invoice once.
- **An e-invoice sent to another environment of the operator** (a test send seen from the live server, or the other way
  round) cannot be asked about here, as today. After 7 days it shows "Delivery not confirmed" as well, because no report
  can come.
- **An e-invoice that went through a connection this server does not have is left as it is:** not asked about and not
  marked, because a connection can be missing only because its settings are missing or cannot be read. The log says so
  once a day until the connection is back.
- **When the operator does not answer,** New Day still asks the other connections, and asks the silent one again at the
  next refresh. An e-invoice whose 7 days have passed is marked "Delivery not confirmed" even then, and the log says that
  the operator did not answer.
- **When New Day cannot read its own list of open deliveries within 30 seconds** (another long job holds the database
  back, or the list cannot be built at all), it skips that company's refresh with a warning in the log and goes on to the
  next company. Nothing is asked or marked, and nothing is lost: what was due is asked at the next refresh.

### Decisions: asking only about open deliveries

50. **Open deliveries.** The delivery of an e-invoice is open while its latest attempt is `sent`, `delivered` or
    `receiver-rejected`; a `delivered` or `receiver-rejected` one only until `StatusWindow` (30 days) after its last change.
    It is no longer open when a newer attempt is requested, when the attempt fails, or when it is marked `unconfirmed`
    (decision 53). The refresh asks only about open deliveries, and reads only them.
51. **The index of open deliveries** is the asynchronous read model `e-invoicing.open-deliveries` (version 1), folded from
    the outbound streams' events and the times they were committed. A row holds the document type and number, the
    attempt, its status and a time.
    - `s|{stream key}`: the latest attempt was sent at that time and has no report. `e-invoice.sent` writes it. A report of
      the same attempt, a new request, a failure and `e-invoice.delivery-unconfirmed` remove it.
    - `c|{company}|{time}|{stream key}|{version}`: a report of the attempt was recorded at that time (UTC,
      `yyyy-MM-ddTHH:mm:ss.fffffffZ`, so the keys sort by time; the stream version keeps two reports of the same instant
      apart). These rows stay. The refresh reads only those of the last `StatusWindow`, so a delivered e-invoice costs
      nothing once 30 days have passed, and nothing has to close it.
    - The refresh of a company reads its `s|` rows and its `c|` rows from now minus `StatusWindow` on. Of each e-invoice
      it takes the row of the latest attempt, and of that attempt the latest time, so a report of an earlier attempt is
      left out.
    - It reads the state of an e-invoice only when the row says it is due (decision 52), and goes by that state: when the
      latest attempt is no longer the row's, or no longer open, the e-invoice is skipped.
    - A read model, not a synchronous projection: the refresh needs the time of each change, and only the log has it. The
      store catches the model up before every read, so the refresh still sees every commit. The commands that send and
      record lock no extra row.
    - The read has a time limit, `EInvoiceWorkerOptions.IndexReadTimeout` (default 30 seconds, real time). A catch-up waits
      while a transaction elsewhere on the server holds the log's high-water mark back, for as long as that runs; and an
      event in the log that no installed module knows stops it. When the index cannot be read within the limit, or at all,
      the refresh of the company asks and marks nothing and logs a warning with the reason. It returns without failing, so
      the poll goes on to the other companies, and it has not finished, so what was due stays due (ES174a, ES174b).
52. **When an open delivery is asked about.** Its age counts from its last change: the sending, or the latest recorded
    report.
    - Under an hour old: at every refresh.
    - From an hour to a day: at the first refresh after each full hour of its age.
    - From a day on: at the first refresh after each full day.
    "After" means since the server last finished a refresh of the company. A server's first refresh of a company after it
    starts asks about every open delivery once. A refresh that fails, is throttled, loses its lease, cannot read the index
    or gets no answer from a channel has not finished, so what was due in it is due in the next one (ES168 to ES168c).
    - The refresh interval and the lease are unchanged (N112 to N123). The lease is taken only when something is due. With
      nothing due, nothing is called, no lease is taken and no interval is used (N117).
53. **A sent attempt without a report.** Once `SentWindow` has passed since its sending (default 7 days,
    `EInvoiceWorkerOptions.SentWindow`), it is due at every refresh. It is asked about once more, and a report that comes
    then is recorded as any report. When the channel still knows nothing, the worker runs
    `e-invoice.record-delivery-unconfirmed`. Its event `e-invoice.delivery-unconfirmed` (attempt, days) makes the status of
    the attempt, and of the e-invoice, `unconfirmed`. The attempt's error is `e-invoice.delivery-unconfirmed`: "No delivery
    report came within 7 days of sending, so the channel is no longer asked about it. Ask the customer whether the
    e-invoice arrived; if it did not, send it again with a reason." (The number of days is the event's.) A later report of
    the attempt clears the error.
    - **An attempt this server cannot ask about** (sent to another environment of its channel, ES29k1, or without a
      message id) is marked at the same point, without a call.
    - **An attempt whose channel this server has no connection for** is not asked about and not marked: the worker cannot
      tell a connection that was taken away from one whose settings are missing or cannot be read, and only the second is
      likely. It stays due, and the worker logs a warning that names the channel and how many open deliveries of the
      company went through it, at most once a day per company and channel, until the connection is back (ES166a).
    - **A channel that does not answer** (it cannot be reached, it fails, or the time limit of a question runs out) is
      asked nothing more in that refresh; the other channels are asked. Then the refresh raises the first failure, as
      before (N116, ES168), and has not finished. An attempt of that channel whose `SentWindow` has passed is marked as
      well, after the same window, whether or not its own question was the one that failed, and the worker logs a warning
      that says the channel did not answer (ES168c).
    - The command is internal, like the other `e-invoice.record-*` commands: only the outbound worker runs it, and it has
      no scope. For an attempt that is not the latest one, or not `sent`, it refuses with
      `e-invoice.attempt-not-awaiting-report` (field `attempt`). For an attempt that is `unconfirmed` already it records
      nothing.
    - The status's labels are "Delivery not confirmed" and "Kohaletoimetamine kinnitamata".
    - Sending again needs a reason, as after any attempt. `e-invoice.record-delivery-status` still records a report for an
      `unconfirmed` attempt. Nothing asks for one now, but a way to ask again would need it.
    - **Not a replaceable rule (#549).** The 7 days and the intervals say how often this server's worker calls the operator
      and when it stops, outside the deterministic core. They decide no amount, posting or document, and the status they
      lead to is changed by any later report. So they are settings of the worker for the whole server (`SentWindow`; the
      intervals are fixed), like the refresh interval and the lease, not a rule per company behind an extension point.
54. **A delivered or rejected one** is asked about on decision 52's intervals until `StatusWindow` (30 days) after its last
    change, and then no more. Only the intervals are new (open question 29). Nothing is recorded when the asking ends.
55. **Books from before the upgrade.** The read model is new, so the first start builds it from the whole log, as it does
    every new read model. E-invoices sent before the upgrade are in it with the times their events were committed. A
    delivered or rejected one is asked about until 30 days after its last change. A sent one without a report is asked
    about until 7 days after its sending; one that is older already is asked about once at the first refresh and then
    marked. Nothing is migrated, and an e-invoice whose asking ended before the upgrade gets no event.
56. **What does not change:** the lease, the throttle and what a refresh logs (N112 to N123), the environment rule
    (ES29k1), the time limit of a question (ES29q1, ES29q2), and the id of a recorded report. Decision 26 and ES60 are not
    built yet. When they are, a send on a channel without delivery status has to stay out of the index, or its `s|` row
    would be read at every refresh.

### Scenarios

Notation and test data as above. SI-1 is sent at T, and a report is recorded at D. A worker refreshes the company without
a lease store unless a row says otherwise; "asked" means one status call for the message, "not asked" also means no outcome
and, for a worker with a lease store, no lease.

| # | Given | When | Then |
| --- | --- | --- | --- |
| ES160 | SI-1 sent at T, no report | The worker refreshes at T + 1 min, T + 30 min and T + 59 min | Asked at each |
| ES161 | ES160 | Then at T + 61 min, T + 90 min and T + 3 h 10 min | Asked at T + 61 min (its first hour came), not at T + 90 min, and once at T + 3 h 10 min (its second and third hours came) |
| ES162 | SI-1 sent at T; the worker refreshed at T + 23 h 59 min | Refreshes at T + 24 h 1 min, T + 36 h and T + 3 d 1 h | Asked, not asked, asked once |
| ES163 | SI-1 reported delivered at D; the worker refreshed at D | Refreshes at D + 40 min, D + 80 min, D + 110 min, D + 29 d 1 min and D + 30 d 1 min | Asked, asked (its first hour came), not asked, asked (its 29th day came), not asked. With a lease store, the last takes no lease (N117) |
| ES163a | SI-1 reported delivered at D, and rejected ("Wrong buyer") at D + 5 d; the worker refreshed at D and at D + 5 d 5 min | A refresh at D + 5 d 30 min | Asked: the rejection is 30 minutes old. Counted from D, nothing would be due before D + 6 d |
| ES164 | SI-1 sent at T, no report; the worker refreshed at T + 6 d 23 h | A refresh at T + 7 d 1 min; then at T + 7 d 2 min and T + 8 d | Asked once; `e-invoice.delivery-unconfirmed` (attempt 1, days 7); the status of SI-1 and of its attempt `unconfirmed`, the error `e-invoice.delivery-unconfirmed` with decision 53's text; the outcome `DeliveryUnconfirmed`. Then not asked, twice |
| ES165 | ES164, but at T + 7 d 1 min the channel reports SI-1 delivered | The refresh | `delivered` recorded, the outcome `StatusRecorded`, nothing marked |
| ES166 | SI-1 sent at T to the `test` environment while the worker's channel is `local` | Refreshes at T + 1 h and T + 7 d 1 min, with a lease store | Never asked. At T + 1 h no outcome and no lease. At T + 7 d 1 min it is marked `unconfirmed` without a call, and no lease is taken |
| ES166a | SI-1 sent at T through a channel the worker has no connection for | Refreshes at T + 1 h, T + 7 d 1 min, T + 7 d 2 min and T + 8 d 2 min, with a lease store | Never asked, never marked, no outcome and no lease; SI-1 stays `sent`. A warning that names the channel at T + 1 h, T + 7 d 1 min and T + 8 d 2 min, none at T + 7 d 2 min |
| ES167 | SI-1 reported delivered 2 h ago and SI-2 3 d ago; a worker that has not refreshed the company yet (a server that just started) | Its first refresh; its next, 2 min later | Both asked once; then neither |
| ES168 | SI-1 sent at T; the worker refreshed at T + 23 h 50 min; the channel cannot be reached at T + 24 h 5 min | A refresh at T + 24 h 5 min, then at T + 24 h 15 min | The first raises `EInvoiceChannelUnavailableException`; the second asks: the day's point is still due |
| ES168a | SI-1 sent at T; the worker refreshed at T + 50 min, with a lease store; another instance began a refresh of the company at T + 60 min | A refresh at T + 61 min, then at T + 63 min | The first is `Throttled` and asks nothing; the second asks: the hour's point is still due |
| ES168b | ES168a without the other instance; at T + 61 min the question stalls past the lease, and another instance takes the company over and ends | A refresh at T + 61 min, then at T + 70 min | The first asks, and drops the answer (N123); the second asks again: the hour's point is still due |
| ES168c | SI-1 and SI-3 went through `fake`, SI-2 through `second`; SI-1 and SI-2 sent at U, SI-3 at U − 7 d + 55 min; the worker refreshed at U + 50 min; at U + 61 min `fake` cannot be reached and `second` reports SI-2 delivered | A refresh at U + 61 min, then at U + 65 min with `fake` back | The first asks `fake` about SI-1 only and `second` about SI-2, records SI-2 delivered, marks SI-3 `unconfirmed` (days 7) with a warning that says `fake` did not answer, and raises `EInvoiceChannelUnavailableException`. The second asks `fake` about SI-1: the hour's point is still due |
| ES169 | 20 e-invoices reported delivered 31 to 50 days ago; SI-21 to SI-23 sent at T | A refresh at T + 1 min | Asked three times. The refresh reads the state of SI-21 to SI-23 and of no other e-invoice, lists no outbound stream and reads no stream's events |
| ES170 | Books from before the upgrade: SI-1 reported delivered 10 days ago, SI-2 sent 8 days ago without a report, SI-3 reported delivered 40 days ago, SI-4 sent 2 days ago; the read model built from that log, as at the first start | The first refresh of a new worker | SI-1, SI-2 and SI-4 asked, SI-3 not; SI-2 marked `unconfirmed` (days 7) |
| ES171 | SI-1 `unconfirmed` | A person sends it again with the reason "Customer asked"; it is sent at U | Attempt 2, asked about from U on, as in ES160 |
| ES172 | SI-1 sent; separately: reported delivered; failed; only requested; never sent as an e-invoice; `unconfirmed` already; attempt 1 while attempt 2 is sent | `e-invoice.record-delivery-unconfirmed` for attempt 1 | Sent: `e-invoice.delivery-unconfirmed` (attempt 1, days 7), the status `unconfirmed` with the error, and simulate equals commit. Delivered, failed, requested, none, and an earlier attempt: `e-invoice.attempt-not-awaiting-report` (field `attempt`). Unconfirmed already: nothing |
| ES172a | SI-1 `unconfirmed` | `e-invoice.record-delivery-status` delivered for attempt 1 | Recorded: the status `delivered`, and the attempt has no error |
| ES173 | — | The contracts | `e-invoice.record-delivery-unconfirmed` is internal and has no scope; `e-invoice.delivery-unconfirmed` is an event; `unconfirmed` is an option of the e-invoice status in the record and in the list, with decision 53's labels |
| ES174 | PostgreSQL: SI-1 sent at T; SI-2 reported delivered 31 days before; SI-3 sent 30 days before, without a report | A worker built on the PostgreSQL kernel refreshes at T + 1 min | SI-1 and SI-3 asked, SI-2 not; SI-3 marked `unconfirmed`. The worker read the read model, caught up |
| ES174a | SI-1 sent at T; the worker refreshed at T + 50 min; at T + 61 min its read of the index does not end, or fails because an event in the log belongs to no installed module | A refresh at T + 61 min with a limit of 1 s, then at T + 65 min with the index readable | The first returns within the limit, without failing: nothing asked or marked, no outcome, a warning for the company. The second asks: the hour's point is still due |
| ES174b | PostgreSQL: SI-1 requested; a transaction elsewhere on the server has an id and stays open; then SI-1 is sent | A refresh with a limit of 2 s; the transaction ends; another refresh | The first returns after the limit, without failing: nothing asked, a warning. The second asks about SI-1 |

### Invariants (property-tested)

- **The index is the open deliveries.** For any order of requests, sends, reports, failures and markings of a few
  e-invoices, at any times, the first refresh of a new worker asks about exactly the deliveries decision 50 gives from the
  outbound states and the times of their events: each open one once, about its latest attempt. The `s|` rows are the
  e-invoices whose latest attempt is `sent`, with the time of its sending, and there is one `c|` row per recorded report.
- **Replay.** Rebuilding the read model from the log gives the same rows.

### Public signatures

```csharp
namespace NewDay.Modules.EInvoicing;

public sealed record EInvoiceWorkerOptions(/* as today */, TimeSpan? SentWindow = null, TimeSpan? IndexReadTimeout = null)
{
    public static TimeSpan DefaultSentWindow { get; }                     // 7 days
    public static TimeSpan DefaultIndexReadTimeout { get; }               // 30 seconds
}

[ContractName("e-invoice.record-delivery-unconfirmed")] [InternalCommand]
public sealed record RecordEInvoiceDeliveryUnconfirmed(Guid CommandId, string DocumentType, string DocumentNo, int Attempt, int Days) : Command(CommandId);

[ContractName("e-invoice.delivery-unconfirmed")]
public sealed record EInvoiceDeliveryUnconfirmed(string DocumentType, string DocumentNo, int Attempt, int Days) : Event;

public enum OutboundEInvoiceStatus { /* as today */, Unconfirmed }
public enum EInvoiceOutcomeKind { /* as today */, DeliveryUnconfirmed }

public static class EInvoiceErrors
{
    public const string DeliveryUnconfirmed = "e-invoice.delivery-unconfirmed";      // the attempt's error
    public const string NotAwaitingReport = "e-invoice.attempt-not-awaiting-report"; // the command's refusal
}

public static class EInvoicingReadNames { public const string OpenDeliveries = "e-invoicing.open-deliveries"; }

/// A row of the read model OpenDeliveries.
public sealed record EInvoiceOpenDelivery(string DocumentType, string DocumentNo, int Attempt, OutboundEInvoiceStatus Status, DateTimeOffset At);
```

### Existing tests, documentation, and what is left out

- **Tests that change on purpose:** the list of internal commands (`InternalCommandContractTests`, IC1), which gains the
  new command, and the contract snapshots. `OutboundWorkerTests.N31_nothing_known_yet_records_nothing` gives its worker the
  test's clock: on the system clock the attempt it sends at the test's start is weeks old, so decision 53 would mark it.
- **Must not change:** N31, N112 to N123, ES29k1, ES29q1, ES29q2, the status window in `PoisonTests`, and the
  `StatusRefresh*` tests. A refresh whose only channel does not answer still raises its failure (N116, N122, ES29q2,
  ES168).
- **Changed by the review of #1077:** ES166 covered both kinds of attempt that cannot be asked about and marked both. An
  attempt through a channel without a connection is now ES166a and is not marked; ES166 keeps the other environment.
- **Documentation:** `Modules.EInvoicing.md` and the generated reference.
- **Not in this amendment:** a way for a person to ask about an `unconfirmed` e-invoice again; a warning at the period
  close for `unconfirmed` e-invoices; decision 26.

## Amendment of 31 Dec 2026: what connecting a company left open (#84)

### For Villem

**Status.** Proposed, 31 Dec 2026 (#84), and built with it. It completes decision 24 and changes nothing about sending.

1. **A request to connect is carried out only at the service it was made for.** One made while New Day used the operator's
   test service never becomes an agreement at the live one. It fails, and the person asks again.
2. **Live needs the environment named.** A request to connect or disconnect at the operator's live service must say `live`.
   The page always says which service it shows, in the dialog and in the request. When the channel has another service by the
   time the request runs, for example after an approval, it is refused.
3. **While the operator does not answer, New Day repeats the request to connect by itself for up to 24 hours,** and the
   operator gets no key to recognise a repeat. It may therefore get the same request more than once. After the 24 hours it is
   not asked again, also when New Day was switched off in between.
4. **After 24 hours the request is given up, although the operator may have said yes.** This is an exception to decision 12,
   by which a send that the operator answered is never given up. A pending request blocks the next one, so it must end. The
   text says that it is not known whether the operator carried it out: ask the operator before trying again.
5. **"Send only" is ticked on the page, while the command's own default stays false.** A person who runs the
   command outside the page and leaves it out asks for receiving as well. The page also says that the operator may charge for a connected company.
6. **A channel that cannot receive refuses a connection with receiving.** The page keeps "Send only" ticked for it.
7. **A connection made at the test service is not shown as one at the live service,** nor the other way round. The page says
   that it was made at the other service, and the company can be connected again.
8. **A request holds for one registration number, the one the person saw.** If the number in the company details is corrected
   before the operator is asked, a request to connect fails and the person asks again. A connection for the old number is shown
   with that number and can be ended until the new number is connected. After that New Day no longer shows it, and its agreement
   may go on and cost money. The page says so before the person connects the new number, but does not stop them. An agreement
   for the old number is not shown either when the operator's yes to it was lost. The way back in both cases: set the old number
   in the company details, end the connection, and set the new number again.
9. **An agreement with the operator may also serve another program.** If the company uses the same operator from another
   program, ending the connection stops that one too, and connecting may change the agreement that is there. New Day cannot
   see this, so the page says it before the person confirms.

### Decisions: connecting a company

- **24a. The environment.** Both requested events carry `Environment`: the one the channel's module describes when the request
  is made. The worker calls the operator only when its connection has the same one, with or without a waiting row and also
  after a restart. Otherwise, or when an event has none, the request fails with `e-invoice.channel-unavailable`, without a
  call.
  Both commands have an optional trailing `Environment`: the one the person decided about. The handler refuses with
  `e-invoice.environment-not-confirmed` (field `environment`, rule `environment-as-described`) when it is not the described
  one, also when an approval runs the stored command later. Without it the command is refused in the same way on a `live`
  channel, so nothing is agreed there by default; on `test` and `local` it may be left out.
- **24b. Waiting and giving up** are as for a send request (decision 11): the pauses, 24 hours, five tries for another failure
  and the lost row (11a). There are four differences. The row is written before the first call. A request without a row
  counts as one the operator may have been asked, so after 24 hours it fails without a call. And it ends after 24 hours also
  when the operator had answered and the answer could not be stored, because a pending request blocks the next one. That is an
  exception to decision 12. Within the 24 hours the operator is asked again after each pause, for the answer itself is not
  kept (#1090). After them it is never called again, whether it had answered or not, and there is no last try as for a send:
  only the recording of the end is tried, for as long as that takes. The text says so when the operator had answered.
- **24c. Who and which errors.** Both commands require a signed-in person (`e-invoice.needs-person`, rule
  `connected-by-person`), so no schedule can run them. Both have the errors of ES54, and `e-invoice.channel-unknown` when the
  channel of the setup is not installed.
- **24d. The state.** `PendingSendOnly` keeps what a pending connect asks for; `SendOnly` changes only when the operator
  accepts. After a disconnect there is no `ConfirmBy`, so `confirmationMissing` is false.
- **24e. A channel described with `Onboards` whose connection does not implement `IEInvoiceOnboarding`** fails the request at
  once, and the text says so.
- **24f. `e-invoice.channel-status`** gains `receives`, from the channel's description. `waitingCount` counts documents only,
  not a connection request. When the state's environment is not the channel's present one, or the state has none, `connection`
  says not connected, without `sendOnly`, `detail` and `confirmBy`, and `confirmationMissing` is false. If the company was
  connected there, `connection.connectedElsewhere` is true. `pending` and `error` are shown as they are.
- **24g. The page and receiving.** A channel described with `Receives` false refuses a connect with `sendOnly` false:
  `e-invoice.receiving-not-supported` (field `sendOnly`, rule `channel-receives`), which suggests `sendOnly` true. "Send only"
  is on by default on the page, and locked for such a channel, while the command's default stays false. The dialog says that the
  operator may charge, and names the service in words: the operator's test service, its live service, or the local stand-in.
  The page always sends the environment it shows. It says in one line when an earlier connection was made at the other service.
  After no answer it reads the state again before the request can be sent again, and a reading that fails keeps the last state
  and the open dialog with its error.
- **24h. The general texts** of `e-invoice.channel-unavailable` and `e-invoice.channel-rejected` speak of a request, not of
  sending, so that they fit both.
- **24i. The registration number.** A request is for one registration number, which both requested events always record.
  - *The commands* have an optional trailing `RegistrationNumber`: the one the person saw. A connect must name the one on the
    company card, that is, the one the channel account has. A disconnect may also name the one that is connected in the channel's
    present environment, also when the card has none now. When none is named, the card's is taken; on a `live` channel one must be
    named. Otherwise `e-invoice.registration-number-not-confirmed` (field `registrationNumber`, rule
    `registration-number-as-on-card`). A company without a number gets `e-invoice.registration-number-missing`, which suggests
    `company.set-details`. Spaces around a number are no part of it, on the card or in the command; spaces inside are. An empty
    text names a number that is not the card's.
  - *The order of the checks:* environment, number, receiving, pending.
  - *The worker* asks with exactly the recorded number. A connect whose number is not the card's any more fails without a call. A
    disconnect keeps its number whatever the card says, and then the operator is not given the card's VAT number. An event
    without a number fails without a call. The error is `e-invoice.channel-unavailable`.
  - *The state* keeps the number of the last accepted request. When the agreement of another number is ended, the one that is
    connected stays connected. An accepted connect for the card's number replaces a connection for another one, whose agreement
    goes on unseen. A connect whose answer was lost was never recorded as connected, so after the card is corrected its number
    cannot be named in a disconnect either. In both cases the history has the number, and the way back is to set it on the card,
    disconnect, and set the new one again.
  - *`e-invoice.channel-status`* has the card's number in the row. `connection.registrationNumber` is the one that is connected
    in the present environment. When they differ, the connection shows as not connected, as in 24f, with
    `connectedForAnotherNumber` true.
  - *The page* names the company and the number in the state and in the dialog, and sends that number. It has "End that
    connection" for one with another number. The disconnect dialog says that the agreement may also serve another program, which
    then stops too; the connect dialog, that connecting may change an existing agreement. While a connection for another number
    is shown, the connect dialog also says, with that number, that it will no longer be shown, that its agreement may go on and
    cost money, and that it should be ended first. The connect is not blocked.
  - *Personal data.* The company's own number is not personal data, also of a sole trader (ADR 0024). It is not written in error
    or log texts.

### Scenarios

| # | Given | When | Then |
| --- | --- | --- | --- |
| ES54a | A channel described as `test` or `live` | Connect or disconnect with another environment; without one on `live`; a command stored under `test` and run under `live` | `e-invoice.environment-not-confirmed`; no event |
| ES54b | A channel with `Receives` false | Connect with `sendOnly` false; with `sendOnly` true | `e-invoice.receiving-not-supported`, suggests `sendOnly` true; requested |
| ES56a | ES50; the operator answers yes, or no; the answer cannot be stored, for 24 or for 72 hours | Rounds; then the answer can be stored | No call after 24 hours; `e-invoice.channel-connection-failed` with `e-invoice.channel-unavailable`; nothing pending |
| ES56b | A connect, or a disconnect, requested in `test`, without a waiting row | A server whose connection is `test`; `live`; before and after a restart | Carried out once; failed with `e-invoice.channel-unavailable` without a call |
| ES56c | A request whose event has no environment | The outbound worker | Failed with `e-invoice.channel-unavailable` without a call |
| ES56d | A request whose operator never answered; the server is then off for 72 hours, and the operator would answer again | Rounds | No further call; `e-invoice.channel-connection-failed` with `e-invoice.channel-unavailable`, not known whether it was carried out |
| ES58a | A company with a number | Connect or disconnect with another number, or an empty one; without one on `live`; a stored command after the card was corrected | `e-invoice.registration-number-not-confirmed`; no event |
| ES58b | A company without a number | Connect or disconnect | `e-invoice.registration-number-missing`, suggests `company.set-details` |
| ES58c | A connect requested; the card is then corrected, before the first call or between two tries | The outbound worker | No further call; `e-invoice.channel-connection-failed`, says that the number was changed |
| ES58d | Connected; the card is then corrected, or emptied | `e-invoice.channel-status`; disconnect with the connected number | Not connected, `connectedForAnotherNumber`; the operator is asked with the connected number |
| ES58e | Connected for the old number; the card has a new one | Disconnect with the new number, accepted | The old one stays connected |
| ES58f | A request whose event has no number | The outbound worker | `e-invoice.channel-connection-failed` without a call |
| ES58g | Connected for the old number; the card has a new one | Connect with the new number, accepted; then the old number on the card, disconnect, the new number on the card | The new one is connected and the old one is not shown; then the operator is asked to end the old one, and the new one stays connected |
| ES58h | A connect for the old number whose answer was lost, given up; the card has a new one | Disconnect with the old number; the same after the card was set back | `e-invoice.registration-number-not-confirmed`; requested |
| ES59a | Connected in `test`, with a text and a last day to confirm; the server is now `live` | `e-invoice.channel-status`; connect with `live` | Not connected, `connectedElsewhere`, no text, no last day, nothing missing; then connected |
