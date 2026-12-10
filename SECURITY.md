# Security policy

## Reporting a vulnerability

Please do not report a vulnerability in a public issue, a pull request or a discussion.

Report it privately through GitHub: open the repository's **Security** tab and choose **Report a vulnerability**.
Only the maintainers see the report. GitHub's help page
[Privately reporting a security vulnerability](https://docs.github.com/en/code-security/security-advisories/guidance-on-reporting-and-writing-information-about-vulnerabilities/privately-reporting-a-security-vulnerability)
describes the form. If the repository shows no **Report a vulnerability** button, open an issue that asks for a
private way to report, and leave out every detail of the problem.

A useful report says:

- which part is affected (the server, the web app, a module, a localization module or a tool) and at which commit;
- how to reproduce it, as short as possible;
- what an attacker gains: which data they can read or change, or which command they can run, and as whom.

## What happens next

We confirm that the report arrived, look into it and tell you what we found. When it is a vulnerability, we agree a
disclosure date with you, fix it, and publish a security advisory with the fix. The advisory credits you unless you
ask us not to.

## Supported versions

New Day ERP has no release yet. Only the latest commit on `main` gets security fixes.

## Scope

In scope: the code in this repository. Out of scope: vulnerabilities in a third-party dependency (please report
those to its project; tell us too if New Day ERP is affected), and instances of New Day ERP that others run.

Test only against an instance you run yourself, never against one that someone else runs, ours included.
