# Updating the API spec

`schema/meraki-openapi.json` is Meraki's OpenAPI v3 document, cut down to what the catalog reads. The bundled version is 1.77.0.

1. Download `openapi/spec3.json` from the release you want of [meraki/openapi](https://github.com/meraki/openapi).
2. Slim it:

   ```bash
   python3 -I tools/spec/slim.py /path/to/spec3.json schema/meraki-openapi.json
   ```

3. Review `Modules/Meraki/Catalog/api-overlay.json`. New operations get a tier from their method and path; the overlay lists the exceptions. Check new paths that return credentials, delete or move something, or act on a device.

To try a spec without rebuilding, set `MERAKI_SPEC_FILE` to a slimmed or full document.
