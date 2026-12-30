# Real schedule photos go here

Name each photo after its week, exactly as below (`.jpg`, `.jpeg` or `.png`):

| File | Week |
| --- | --- |
| `week29.jpg` … `week43.jpg` | one photo per week |
| `week31.jpg` and `week31-revised.jpg` | first and revised version of week 31 |
| `week33-revised.jpg` | revised week 33 |
| `week38.jpg` and `week38-revision.jpg` | week 38 and its (unchanged) revision |

Then run `dotnet test`. Each photo is checked against the expected-results table: every day must be
read exactly right, or held back with a flag. Weeks with no photo are reported as skipped.

`synthetic/` and `synthetic-edge/` are generated test images (fake coworkers); they are re-created if missing.
Real photos show coworkers' hours, so this folder's photos should stay on this PC (`.gitignore` excludes them).

## Names for the real photos

The tests and generated images use an invented person. Tests on real photos need the real name printed
on them; put it in `fixtures/local.txt` (also excluded from git), one `key=value` per line:

```
me=Last, First Middle
me-short=First Last
on-both-sheets=<a first name on both your schedule and fixtures/online/fsb_247.png>
```

Without the file those tests are skipped.
