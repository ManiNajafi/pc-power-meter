# PC Power Meter

Windows service and tray app that tracks your PC's electricity use and calculates its cost with tiered tariffs. Persian UI, Jalali dates.

<div dir="rtl">

## امکانات

- سرویس ویندوز که مصرف پردازنده و گرافیک را هر ۲ ثانیه می‌خواند و هر دقیقه ذخیره می‌کند
- گزارش مصرف، هزینه و ساعت روشن بودن بین دو تاریخ شمسی
- محاسبه‌ی هزینه با نرخ پلکانی، مالیات و عوارض، با در نظر گرفتن مصرف بقیه‌ی خانه
- برنامه‌ی دسکتاپ با آیکون کنار ساعت که وات لحظه‌ای را نشان می‌دهد

## پیش‌نیازها

- ویندوز ۱۱ (۶۴ بیتی)، WebView2 Runtime و NET 10 SDK.
- پردازنده: شمارنده‌ی `Energy Meter` ویندوز با نمونه‌ی `RAPL_Package0_PKG`
- گرافیک: NVIDIA با پشتیبانی NVML از شمارنده‌ی انرژی

روی Ryzen 7 5700G و RTX 3060 آزمایش شده است. سنسوری که پیدا نشود صفر حساب می‌شود.

## ساخت و نصب

</div>

```powershell
dotnet publish PowerMeter.csproj -c Release -o publish
dotnet publish App\PowerMeterApp.csproj -c Release -o publish\app
powershell -ExecutionPolicy Bypass -File .\install.ps1
```

<div dir="rtl">

اسکریپت نصب دسترسی ادمین می‌خواهد. بعد از نصب، برنامه را از میانبر PowerMeter یا نشانی `http://localhost:5858` باز کنید. حذف با `uninstall.ps1` انجام می‌شود و داده‌ها در `C:\ProgramData\PowerMeter` می‌مانند.

## دقت

مادربرد، رم، دیسک و فن سنسور ندارند و با وات ثابت حساب می‌شوند (پیش‌فرض ۲۵ وات). بازده پاور هم پیش‌فرض ۸۵٪ است. برای دقت بیشتر، این دو را با یک وات‌متر پریزی تنظیم کنید. مصرف زمان خواب و خاموشی ثبت نمی‌شود.

نرخ برق پیش‌فرضی وجود ندارد؛ آن را از قبض خودتان وارد کنید.

</div>

## Development

```powershell
dotnet run --project PowerMeter.csproj -- --Port=5859 --DataDir=.dev-data
```

## Credits

UI pass based on [unslop](https://x.com/heydamir) by Damir Sokolovsky, CC BY 4.0. Icons follow [Lucide](https://lucide.dev) (ISC).
