# Arelle, the XBRL validator of the Estonian annual report's conformance tests (docs/specs/annual-report.md decision 18, E7).
# Tests only: this image is built on the machine that runs the tests and never ships. The build needs the network for the
# Python packages; the tests run the container without one.
FROM python:3.13-slim-trixie@sha256:608ead88b4be5e5f73e861b3fc7cc07076c9565a907051140a252e4d7be36534
COPY requirements.txt /opt/arelle/requirements.txt
RUN pip install --no-cache-dir --disable-pip-version-check --require-hashes --only-binary :all: -r /opt/arelle/requirements.txt \
    && useradd --uid 1000 --create-home arelle \
    && install -d -o arelle /arelle-config /work
USER arelle
CMD ["sleep", "infinity"]
