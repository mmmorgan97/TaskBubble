# TaskBubble

A soap bubble that floats on your Windows desktop with the task you are on written inside it. A small cat keeps it in the air.

![The task bubble with the cat, and all tasks open](docs/bubbles.png)

[العربية بالأسفل](#بالعربي)

## What it does

- **Your current task is always in view.** The other tasks are small bubbles around it. Hold Ctrl and rest the mouse on the big one, and they all grow; click one to make it the main task.
- **Each task can have a folder, or a single file of any type.** The bubble shows the last file that changed there, and keeps a list of what was added, changed or renamed.
- **It follows your work.** Open a task's file, or a file from its folder, and that task becomes the main one.
- **It counts real working time.** Only time on a task's file, or on files from its folder, counts. Working on that folder through the Claude app counts too, while you are at the computer. If you leave the computer for three minutes or more, none of that time is counted.
- **It keeps an Excel log.** `Work log.xlsx` lists finished tasks (start, end, actual time) and the hours worked each day. You can colour it or add your own columns; they are kept.
- **It reminds you where you stopped** when you come back after a break.
- **Add a task from Windows:** right-click any folder or file and choose *Add task* (on Windows 11, under *Show more options*).
- **It keeps clear of your work.** It moves away from the mouse and from the place where you click or type. Hold Ctrl and it stays where it is, so you can catch it, open it or throw it.
- **It has an icon next to the clock** with the same menu and the other tasks, so you do not have to catch the bubble.
- **It keeps off videos.** While a video plays in a window, the bubble stays beside it, or hides if there is no room.
- Arabic and English, switched from the settings.

## Get it

Download `TaskBubble.exe` from the [latest release](../../releases/latest), put it in a folder of its own and run it. There is nothing to install.

- It needs 64-bit Windows 10 or 11 with .NET Framework 4.8. It has only been tested on Windows 11.
- The file is not signed, so Windows may warn you the first time.
- Your tasks and hours are saved next to the program, so move the whole folder, not only the `.exe`.
- On first start it adds *Add task* to the right-click menu of folders and files. You can turn that off in the settings.

Click the icon next to the clock, or right-click the bubble while holding Ctrl, for the menu and the settings. Windows may put the icon under the small arrow; drag it out to keep it in view.

## Privacy

There is no network code in the program, and nothing leaves your computer. To know which task you are on, it looks at the title of the window in front every two seconds. It remembers only files that are inside a task's own folder. If the window in front is the Claude app, it also reads that conversation's name and folder from the files Claude Code keeps on your computer (`.claude\projects`), and nothing else in them. While a program is playing sound and keeping the screen on, as video players do, it compares tiny pictures of the screen to see which part is moving. They are never saved. To keep clear of your work it asks Windows when something was pressed and where the text cursor is, never which key.

## Build it yourself

It uses the C# compiler that comes with Windows, so there is nothing to download. From PowerShell:

```powershell
powershell -ExecutionPolicy Bypass -File src\build.ps1
```

This makes `TaskBubble.exe` in the main folder. To run the tests (bubbles and cards will flash on the screen for about 25 seconds):

```powershell
powershell -ExecutionPolicy Bypass -File src\test.ps1 -Out C:\some\scratch\folder
```

## License

[MIT](LICENSE): free to use, change and share, also commercially.

---

<div dir="rtl">

## بالعربي

فقاعة صابون عايمة على شاشة ويندوز ومكتوب جواها المهمة اللي شغال عليها، ومعاها قطة صغيرة بتضربها عشان تفضل طايرة.

- **مهمتك الحالية قدامك دايمًا**، وباقي المهام فقاقيع صغيرة حواليها. دوس Ctrl واقف بالماوس على الكبيرة وكلهم يكبروا، ودوس على أي واحدة تبقى هي الأساسية.
- **اربط كل مهمة بفولدر أو بملف واحد من أي نوع**، والبرنامج يعرفك آخر ملف اتغير فيه.
- **بيحسب الوقت الفعلي بس**: الوقت اللي قدامك فيه ملف المهمة أو ملف من فولدرها. لو سبت الجهاز 3 دقايق أو أكتر، الفترة دي ما بتتحسبش.
- **شيت إكسيل** فيه المهام اللي خلصت وساعات الشغل كل يوم.
- **كليك يمين على أي فولدر أو ملف** > إضافة تاسك.
- **بتبعد عن مكان شغلك**: بتبعد عن الماوس وعن المكان اللي بتكتب فيه، ومع Ctrl بتثبت مكانها عشان تمسكها.
- **أيقونة جنب الساعة** فيها نفس القايمة وباقي المهام، من غير ما تمسك الفقاعة.
- **بتبعد عن الفيديو**: لو بتتفرج على فيديو في شباك، الفقاعة بتقعد جنبه، ولو مفيش مكان بتستخبى.
- عربي وإنجليزي من الإعدادات.

**التشغيل:** نزّل `TaskBubble.exe` من [آخر إصدار](../../releases/latest)، وحطه في فولدر لوحده وشغّله. مش محتاج تثبيت.

**الخصوصية:** البرنامج ما بيتصلش بالإنترنت، وكل بياناتك بتفضل على جهازك.

**الرخصة:** [MIT](LICENSE)، مجاني تمامًا للاستخدام والتعديل والنشر.

</div>
