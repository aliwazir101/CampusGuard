# CampusGuard evaluation data: collection protocol

For the collection team (interns and staff). Purpose: a labelled set of photos and clips, recorded on the real cameras,
to measure recognition accuracy. Evaluation only: nothing collected here is ever enrolled into a live system.

## Rules (read first)

1. Signed consent before any photo or clip (forms below, English or Urdu). Adults (18+) only. No consent, no recording.
2. Everything is stored under `D:\CampusGuardData\Eval\` only. Never in the code repository, never in `%TEMP%`,
   never on a phone, USB stick, e-mail, WhatsApp or cloud drive. Delete phone photos after copying them.
3. Files carry subject CODES, not names: `S01, S02...` for people who will be enrolled, `U01, U02...` for people who
   will never be enrolled. The name-to-code sheet is on paper with the project lead, not in the dataset.
4. Withdrawal: the person tells any team member; mark `withdrawn = yes` in `subjects.csv` the same day; the project lead
   deletes their files within 7 days.
5. Never ask anyone to remove a religious covering. Record accessories only as the person normally wears them or freely agrees to.
6. Camera passwords are typed when asked and never written into a file, a script or a chat.

## Who and how many

- Target: 30 or more enrolled subjects (`S`) and 10 or more never-enrolled subjects (`U`). Minimum to start: 15 + 5.
  Six people alone cannot support a false-match figure. Mix ages, men and women, beards, glasses, hijab.
- Every subject is recorded on each deployment camera (today: `Main Gate` and `ANPR`; codes `GATE`, `ANPR`).

## Enrollment photos (per `S` subject, on a different day from the test clips)

| set | what | count |
|---|---|---|
| `webcam` | office webcam, as enrollment is done today | 5 |
| `phone` | plain phone or ID-style photo, face filling at most a third of the picture | 2 |
| `ipcam` | snapshots from the deployment camera at 2 to 3 m: frontal, slightly left, slightly right, chin slightly down, neutral | 5 per camera |

One face per photo. Save as `enroll\<code>\<code>_<set>_<n>.jpg` and add one row per file to `enroll.csv`.

## Test clips (per subject, per camera, per lighting session)

Floor marks with tape at 1, 2, 3, 4, 6 and 8 m from the camera, on the camera's centre line.
A phone timer beeps every 8 seconds; the subject changes position on each beep. Start the recording on a beep, with the
subject at the first position: the evaluation reads distance and angle from that 8-second rhythm. If a clip drifts,
add its positions to `segments.csv` (seconds from the start of the clip).

| clip | what the subject does | tier |
|---|---|---|
| A ladder | stand facing the camera at 8, 6, 4, 3, 2, 1 m, one beep each (about 50 s) | 1 |
| C walk | walk at normal pace from 8 m to 1 m and out of view; two takes | 1 |
| B angles | at 2 m: frontal, 30 left, 30 right, 60 left, 60 right, one beep each; then the same at 4 m as a second clip | 2 |
| D accessories | repeat C, and stand 8 s at 2 m and 4 m, once per accessory: cap, glasses, mask, hijab/dupatta | 2 |
| E group | 3 to 5 people (mix of `S` and `U`) walk through together; two takes | 2 |

Lighting sessions: `day`, `evening` (lamps or the camera's night mode) and `backlit` (bright door or window behind the person).
Tier 1 in day and evening first for everyone; then tier 2 and backlit.
Only the listed subjects in view. If someone else walks through, set `bystanders = yes` or record again.
`U` subjects record clips A and C only, and appear in group clips.

## Camera settings

Record the MAIN stream exactly as the pilot uses it; do not tune the camera for the test.
Write the settings once per camera into `cameras.csv`: model, resolution (2688x1520), frame rate, codec, bit rate,
lens, mounting height, WDR/BLC, shutter limit, day/night mode. If a setting is changed later, add a new camera code.

Recording keeps the camera's own video bytes (no re-encoding) and the camera's own frame rate: do not set one.
In PowerShell:

1. Once per session, type the camera's main-stream address at the masked prompt. Nothing is shown, saved or kept in
   the command history:

       $cam = Read-Host 'Camera address' -AsSecureString

2. One clip. Change only the file name and `-t` (seconds: 60 for a ladder clip, 30 for a walk):

       ffmpeg -hide_banner -loglevel quiet -stats -rtsp_transport tcp -i ([Net.NetworkCredential]::new('', $cam).Password) -map 0:v:0 -c copy -t 60 'D:\CampusGuardData\Eval\datasets\<dataset>\clips\<camera>\<clip_id>.mkv'

3. At the end of the session:

       Remove-Variable cam

Stop early with `q`. Never change `-loglevel quiet`: at `-loglevel error` ffmpeg prints the whole camera address,
password included, when the connection fails (tested 2026-12-06 with a dummy address). The progress line still shows.
The price is that a failure is silent: if the command returns at once, or the file is missing or empty, type the address
again (step 1). After two or three failures wait a few minutes: the Dahua camera locks out. Do not retry in a loop.
While a clip records, the address is part of the ffmpeg process's command line, visible in Task Manager on this PC only:
nobody else should be signed in to the PC during a session.
Do not use the NVR's export: it may re-encode.

The helper script does the same in one line per clip, with the same masked prompt and quiet ffmpeg, and checks the
names and the dataset folder first (from the repository folder):

    $cam = Read-Host 'Camera address' -AsSecureString
    .\tools\Record-EvalClip.ps1 -Dataset <dataset> -Camera GATE -ClipId GATE_S07_day_C2 -Seconds 30 -Address $cam
    Remove-Variable cam

It writes only `clips\<camera>\<clip_id>.mkv`, refuses to overwrite a take, never retries, and prints the row to add to
`clips.csv`.

## Folder and manifest layout

    D:\CampusGuardData\Eval\datasets\<dataset>\
        subjects.csv    subject_code, enrolled, consent_form_no, withdrawn, attributes
        cameras.csv     camera_code, model, resolution, fps, codec, bitrate_kbps, lens_mm, mount_height_m, notes
        enroll.csv      file, subject_code, enroll_set, camera_code, captured_on
        clips.csv       clip_id, file, camera_code, subjects, protocol, distance_m, angle_deg, lighting, accessories,
                        motion, group_size, bystanders, recorded_on, notes
        segments.csv    (optional) clip_id, start_s, end_s, distance_m, angle_deg
        enroll\<subject_code>\...jpg
        clips\<camera_code>\<clip_id>.mkv

Clip id: `<camera>_<subject or G+number>_<lighting>_<clip letter><take>`, for example `GATE_S07_day_C2`, `GATE_G03_evening_E1`.

| column | allowed values |
|---|---|
| `subjects` | one code, or several separated by `;` |
| `protocol` | `ladder8`, `angles8@2m`, `angles8@4m`, `walk`, `stand`, `group` |
| `distance_m` | a number, or `8-1` for a walk; empty for ladder clips |
| `angle_deg` | `0`, `30`, `60` (left and right are not told apart); empty for ladder and angle clips |
| `lighting` | `day`, `evening`, `ir`, `backlit` |
| `accessories` | `none`, `cap`, `glasses`, `sunglasses`, `mask`, `hijab`, joined with `+` |
| `motion` | `stand`, `walk` |

Fill the CSV on the day of recording. A clip without a row is not used. Then check the dataset (it writes nothing):

    CampusGuard.VisionWorker.exe --face-eval-validate D:\CampusGuardData\Eval\datasets\<dataset>

Evaluation runs write their results to `D:\CampusGuardData\Eval\Reports\`; see `docs/rec/EVALUATION.md`.

## What to expect (so nobody is surprised)

Face width in pixels is about `0.15 m x focal length in pixels / distance`. For a 2688 px wide picture
(estimates; the lens of each camera goes into `cameras.csv`):

| distance | 2.8 mm lens | 3.6 mm lens | 6 mm lens |
|---:|---:|---:|---:|
| 1 m | 160 px | 225 px | 415 px |
| 2 m | 80 px | 110 px | 205 px |
| 3 m | 53 px | 75 px | 140 px |
| 4 m | 40 px | 55 px | 105 px |
| 6 m | 26 px | 37 px | 70 px |
| 8 m | 20 px | 28 px | 52 px |

The system does not attempt recognition below 50 px today. Far marks on a wide lens test detection only. That is expected; record them anyway.

---

## Consent form (English)

**CampusGuard face recognition evaluation - consent to take part**

**Purpose.** CampusGuard is a camera-based security system that recognises faces. We want to measure how accurately it
works at different distances, angles and lighting, and with caps, glasses, masks and hijab. For this we need photos and
short videos of volunteers.

**What we collect.** A few photos of your face and short videos of you standing and walking in front of the camera.
In the data your name is replaced by a code number. The list linking names to codes is kept separately by the project lead.

**Evaluation only.** The data is used only to measure and improve the system's accuracy. It is not used for attendance,
monitoring, discipline or any other purpose. Your face is not added to any live system or watchlist. The data is not
given to anyone outside the project and is not uploaded to the internet or any cloud service. Results are published as
overall numbers only, never as pictures.

**Storage and retention.** The data is kept on an access-restricted computer at [organisation], reachable only by the
project team. It is kept until [date] (at most 12 months after collection) and then permanently deleted.

**Withdrawal.** Taking part is voluntary. You may withdraw at any time, without giving a reason, and it will have no
effect on your studies, job or any service. All your photos and videos are deleted within 7 days of your request.
Contact: [name, phone, e-mail].

**Declaration.** I have read this information (or it was read to me) and I understand it. I am 18 or older. I agree to take part of my own free will.

- [ ] I allow my photos and videos to be used for the evaluation described above only.
- [ ] (Optional) I agree to be recorded with a cap / glasses / mask.

Name: ____________  Signature or thumbprint: ____________  Date: ____________

Code (filled by the team): ________  Team member / witness: ____________

## رضامندی فارم (Urdu)

<div dir="rtl" lang="ur">

**کیمپس گارڈ (CampusGuard) چہرہ شناخت کی جانچ - شرکت کے لیے رضامندی**

**مقصد۔** کیمپس گارڈ ایک سیکیورٹی نظام ہے جو کیمرے کی مدد سے چہرہ پہچانتا ہے۔ ہم یہ ناپنا چاہتے ہیں کہ یہ نظام مختلف فاصلوں، زاویوں اور روشنی میں، اور ٹوپی، عینک، ماسک اور حجاب کے ساتھ کتنا درست کام کرتا ہے۔ اس کے لیے ہمیں رضاکاروں کی تصاویر اور مختصر ویڈیوز درکار ہیں۔

**ہم کیا جمع کریں گے۔** آپ کے چہرے کی چند تصاویر، اور کیمرے کے سامنے کھڑے ہونے اور چلنے کی مختصر ویڈیوز۔ ڈیٹا میں آپ کے نام کی جگہ ایک کوڈ نمبر استعمال ہوگا۔ نام اور کوڈ کی فہرست الگ رکھی جائے گی اور صرف پراجیکٹ کے سربراہ کے پاس ہوگی۔

**صرف جانچ کے لیے۔** یہ ڈیٹا صرف نظام کی درستگی ناپنے اور بہتر بنانے کے لیے استعمال ہوگا۔ یہ حاضری، نگرانی، تادیبی کارروائی یا کسی اور مقصد کے لیے استعمال نہیں ہوگا۔ آپ کا چہرہ کسی چلتے ہوئے (لائیو) نظام یا واچ لسٹ میں شامل نہیں کیا جائے گا۔ یہ ڈیٹا پراجیکٹ سے باہر کسی کو نہیں دیا جائے گا اور انٹرنیٹ یا کلاؤڈ پر اپ لوڈ نہیں ہوگا۔ نتائج صرف مجموعی اعداد و شمار کی صورت میں شائع ہوں گے، کوئی تصویر شائع نہیں ہوگی۔

**حفاظت اور مدت۔** ڈیٹا [ادارے کا نام] کے ایک محفوظ کمپیوٹر پر رکھا جائے گا جس تک صرف پراجیکٹ ٹیم کی رسائی ہے۔ یہ ڈیٹا [تاریخ] تک (جمع کرنے کے بعد زیادہ سے زیادہ ۱۲ ماہ) رکھا جائے گا اور اس کے بعد مستقل طور پر مٹا دیا جائے گا۔

**رضامندی واپس لینا۔** شرکت مکمل طور پر رضاکارانہ ہے۔ آپ کسی بھی وقت، کوئی وجہ بتائے بغیر، اپنی رضامندی واپس لے سکتے ہیں۔ اس کا آپ کی تعلیم، ملازمت یا کسی سہولت پر کوئی اثر نہیں پڑے گا۔ درخواست ملنے کے ۷ دن کے اندر آپ کی تمام تصاویر اور ویڈیوز مٹا دی جائیں گی۔ رابطہ: [نام، فون، ای میل]۔

**اقرار۔** میں نے یہ معلومات پڑھ لی ہیں (یا مجھے پڑھ کر سنائی گئی ہیں) اور سمجھ لی ہیں۔ میری عمر ۱۸ سال یا اس سے زیادہ ہے۔ میں اپنی مرضی سے شرکت پر رضامند ہوں۔

- [ ] میں اجازت دیتا/دیتی ہوں کہ میری تصاویر اور ویڈیوز صرف اوپر بیان کی گئی جانچ کے لیے استعمال کی جائیں۔
- [ ] (اختیاری) میں ٹوپی / عینک / ماسک کے ساتھ ریکارڈنگ پر رضامند ہوں۔

نام: ____________  دستخط یا انگوٹھے کا نشان: ____________  تاریخ: ____________

کوڈ نمبر (ٹیم پُر کرے گی): ________  ٹیم ممبر / گواہ: ____________

</div>

Note for the project lead: both forms are templates. Fill the bracketed fields, have a native Urdu reader proofread the
Urdu text, and have the institution's legal adviser confirm the wording before first use.
