using System;
using System.Globalization;

namespace Pulsar4X.Api
{
     public static class Stringify
    {

        public static string Quantity(double number, string format = "0.###", bool fullSuffix = false)
        {
            string stringCount = "0";
            double absCnt = Math.Abs(number);
            double cnt;
            if (absCnt > 1.0e15)
            {
                cnt = number * 1.0e-15;
                stringCount = cnt.ToString(format) + (fullSuffix ? " quadrillion" : "Q");
            }
            else if (absCnt > 1.0e12)
            {
                cnt = number * 1.0e-12;
                stringCount = cnt.ToString(format) + (fullSuffix ? " trillion" : "T");  // Trillion
            }
            else if (absCnt > 1.0e9)
            {
                cnt = number * 1.0e-9;
                stringCount = cnt.ToString(format) + (fullSuffix ? " billion" : "B");  // Billion
            }
            else if (absCnt > 1.0e6)
            {
                cnt = number * 1.0e-6;
                stringCount = cnt.ToString(format) + (fullSuffix ? " million" : "M");  // Million
            }
            else if (absCnt > 1.0e3)
            {
                cnt = number * 1.0e-3;
                stringCount = cnt.ToString(format) + (fullSuffix ? " thousand" : "k");  // Thousand
            }
            else if (absCnt > 0)
            {
                stringCount = number.ToString(format);
            }
            else if (absCnt > 1.0e-6)
            {
                cnt = number * 1.0e-3;
                stringCount = cnt.ToString(format) +(fullSuffix? " milli" : "m");
            }
            else {
                stringCount = number.ToString(format);
            }

            return stringCount;
        }

        /// <summary>Amounts from this size up are shortened by <see cref="Money(decimal, int, CultureInfo?)"/>.</summary>
        public const decimal MoneyShortFrom = 1_000_000m;

        static readonly string[] MoneySuffixes = { "M", "B", "T", "Q" };

        /// <summary>
        /// Money in the culture's currency format. Under a million it is exact with <paramref name="decimals"/>
        /// places ("$12,345.00", or "$12,345" with 0). From a million up it is shortened to two places and a
        /// suffix after the number: "$1.25M", "-$3.40B", "$7.00T", "$2.50Q" (quadrillion; larger stays in Q).
        /// The culture places the sign and symbol, so "1,25M €" or "($3.40B)" where that is its pattern.
        /// </summary>
        public static string Money(decimal amount, int decimals = 2, CultureInfo? culture = null)
        {
            culture ??= CultureInfo.CurrentCulture;
            if (Math.Abs(amount) < MoneyShortFrom)
                return amount.ToString("C" + decimals, culture);

            decimal scaled = amount / MoneyShortFrom;
            int suffix = 0;
            // Move up while the rounded figure would read 1,000 or more ("$1,000.00M" is "$1.00B").
            while (suffix < MoneySuffixes.Length - 1 && Math.Abs(Math.Round(scaled, 2)) >= 1000m)
            {
                scaled /= 1000m;
                suffix++;
            }

            string text = scaled.ToString("C2", culture);
            int lastDigit = -1;
            for (int i = text.Length - 1; i >= 0; i--)
            {
                if (char.IsDigit(text[i]))
                {
                    lastDigit = i;
                    break;
                }
            }
            return text.Insert(lastDigit + 1, MoneySuffixes[suffix]);
        }

        /// <summary><see cref="Money(decimal, int, CultureInfo?)"/> for a double; NaN, infinity and amounts
        /// beyond decimal's range use the culture's plain currency format.</summary>
        public static string Money(double amount, int decimals = 2, CultureInfo? culture = null)
        {
            if (double.IsNaN(amount) || double.IsInfinity(amount) || Math.Abs(amount) >= 7.9e28)
                return amount.ToString("C" + decimals, culture ?? CultureInfo.CurrentCulture);
            return Money((decimal)amount, decimals, culture);
        }

        /// <summary>The exact amount for a tooltip under a shortened <see cref="Money(decimal, int, CultureInfo?)"/>,
        /// or empty when the amount was not shortened.</summary>
        public static string MoneyExactTip(decimal amount, int decimals = 2, CultureInfo? culture = null)
            => Math.Abs(amount) < MoneyShortFrom ? "" : amount.ToString("C" + decimals, culture ?? CultureInfo.CurrentCulture);


        /// <summary>
        /// Energy over time
        /// </summary>
        /// <param name="amountInKw"></param>
        /// <param name="format"></param>
        /// <returns></returns>
        public static string Power(double amountInKw, string format = "0.###")
        {
            // A deficit takes the unit of its size: -151,960 kW is -151.96 MW, not -151959583 mW.
            if (amountInKw < 0)
                return "-" + Power(-amountInKw, format);
            if (amountInKw == 0)
                return "0 KW";
            string stringPower = "0 Kw";
            if (amountInKw >= 1e12)
            {
                amountInKw = amountInKw * 1e-12;
                stringPower = amountInKw.ToString(format) + " PW";
            }
            else if (amountInKw >= 1e9)
            {
                amountInKw = amountInKw * 1e-9;
                stringPower = amountInKw.ToString(format) + " TW";
            }
            else if (amountInKw >= 1e6)
            {
                amountInKw = amountInKw * 1e-6;
                stringPower = amountInKw.ToString(format) + " GW";
            }
            else if (amountInKw >= 1000)
            {
                amountInKw = amountInKw * 0.001;
                stringPower = amountInKw.ToString(format) + " MW";
            }
            else if (amountInKw > 0.1)
            {
                stringPower = amountInKw.ToString(format) + " KW";
            }
            else if (amountInKw > 0.001)
            {
                amountInKw = amountInKw * 1000;
                stringPower = amountInKw.ToString(format) + " W";
            }
            else if (amountInKw < 0.001)
            {
                amountInKw = amountInKw * 1e6;
                stringPower = amountInKw.ToString(format) + " mW";
            }

            else { stringPower = amountInKw.ToString(format) + " KW"; }

            return stringPower;
        }

        /// <summary>
        /// Build energy, given in kWh, shown as kWh, MWh, GWh or TWh.
        /// </summary>
        public static string EnergyKwh(double amountInKwh, string format = "0.##")
        {
            double a = Math.Abs(amountInKwh);
            if (a >= 1e9)
                return (amountInKwh * 1e-9).ToString(format) + " TWh";
            if (a >= 1e6)
                return (amountInKwh * 1e-6).ToString(format) + " GWh";
            if (a >= 1e3)
                return (amountInKwh * 1e-3).ToString(format) + " MWh";
            return amountInKwh.ToString(format) + " kWh";
        }

        /// <summary>
        /// stored energy
        /// </summary>
        /// <param name="amountInKj"></param>
        /// <param name="format"></param>
        /// <returns></returns>
        public static string Energy(double amountInKj, string format = "0.###")
        {
            string stringPower = "0 Kj";
            if (amountInKj > 100000000)
            {
                amountInKj = amountInKj * 0.00000001;
                stringPower = amountInKj.ToString(format) + " GJ";
            }
            else if (amountInKj > 100000)
            {
                amountInKj = amountInKj * 0.001;
                stringPower = amountInKj.ToString(format) + " MJ";
            }
            else if (amountInKj < 0.1)
            {
                amountInKj = amountInKj * 1000;
                stringPower = amountInKj.ToString(format) + " J";
            }
            else if (amountInKj < 0.0001)
            {
                amountInKj = amountInKj * 1000000;
                stringPower = amountInKj.ToString(format) + " mJ";
            }

            else { stringPower = amountInKj.ToString(format) + " kJ"; }

            return stringPower;
        }

        // Tonne-based mass units, largest first. 1 tonne (T) = 1000 kg, then each step is
        // x1000: KT, MT, GT, TT, PT, ET, ZT, YT — enough to cover ship parts up to stellar masses.
        private static readonly (double ScaleInKg, string Unit)[] _massTiers =
        {
            (1e27, " YT"),
            (1e24, " ZT"),
            (1e21, " ET"),
            (1e18, " PT"),
            (1e15, " TT"),
            (1e12, " GT"),
            (1e9,  " MT"),
            (1e6,  " KT"),
            (1e3,  " T"),
        };

        /// <summary>
        /// Formats a mass in kilograms into a human-readable string with an appropriate SI prefix
        /// (e.g. "2.5 KT" for 2,500 kg, "4.1 MT" for 4,100,000 kg). For very small masses, it falls
        /// back to kg with the specified number of decimal places (e.g. "0.75 Kg"). Note that this
        /// method is not intended for formatting celestial body masses; use <see cref="CelestialMass"/> instead.
        /// </summary>
        /// <param name="amountInKg"> The mass in kilograms to format. </param>
        /// <param name="format"> The format string for the numeric value. </param>
        /// <returns> A human-readable string representing the mass with an appropriate SI prefix. </returns>
        public static string Mass(double amountInKg, string format = "0.###")
        {
            double absKg = Math.Abs(amountInKg);
            foreach (var (scaleInKg, unit) in _massTiers)
            {
                if (absKg >= scaleInKg)
                    return (amountInKg / scaleInKg).ToString(format) + unit;
            }
            return amountInKg.ToString(format) + " Kg";
        }

        private const double LunarMassKg = 7.342e22;
        private const double EarthMassKg = 5.972e24;
        private const double SolarMassKg = 1.989e30;

        /// <summary>
        /// Formats a celestial body's mass relative to a familiar reference body — Sol,
        /// Earth, or Luna — so the numbers stay human-readable (e.g. "0.11× Earths",
        /// "4.5× Lunas", "1× Sols") instead of astronomically large tonnages. Falls back to
        /// <see cref="Mass"/> for bodies too small to sensibly relate to Luna.
        /// </summary>
        public static string CelestialMass(double amountInKg, string format = "0.##")
        {
            double absKg = Math.Abs(amountInKg);
            if (absKg >= 0.1 * SolarMassKg)
                return (amountInKg / SolarMassKg).ToString(format) + "× Sols";
            if (absKg >= 0.1 * EarthMassKg)
                return (amountInKg / EarthMassKg).ToString(format) + "× Earths";
            if (absKg >= 0.001 * LunarMassKg)
                return (amountInKg / LunarMassKg).ToString(format) + "× Lunas";
            return Mass(amountInKg, format);
        }

        /// <summary>
        /// Formats a volume in cubic metres. The prefix is on the metre, then cubed,
        /// so 1 km³ is 1e9 m³ and ship-scale volumes stay in m³.
        /// </summary>
        public static string Volume(double volume_m, string format = "0.###")
        {
            double abs = Math.Abs(volume_m);
            if (abs >= 1.0e54)
                return (volume_m * 1.0e-54).ToString(format) + " Em^3";
            if (abs >= 1.0e45)
                return (volume_m * 1.0e-45).ToString(format) + " Pm^3";
            if (abs >= 1.0e36)
                return (volume_m * 1.0e-36).ToString(format) + " Tm^3";
            if (abs >= 1.0e27)
                return (volume_m * 1.0e-27).ToString(format) + " Gm^3";
            if (abs >= 1.0e18)
                return (volume_m * 1.0e-18).ToString(format) + " Mm^3";
            if (abs >= 1.0e9)
                return (volume_m * 1.0e-9).ToString(format) + " Km^3";
            return volume_m.ToString(format) + " m^3";
        }

        /// <summary>
        /// Formats an area in square metres. The prefix is on the metre, then squared,
        /// so 1 km² is 1e6 m².
        /// </summary>
        public static string Area(double area_m2, string format = "0.###")
        {
            double abs = Math.Abs(area_m2);
            if (abs >= 1.0e36)
                return (area_m2 * 1.0e-36).ToString(format) + " Em^2";
            if (abs >= 1.0e30)
                return (area_m2 * 1.0e-30).ToString(format) + " Pm^2";
            if (abs >= 1.0e24)
                return (area_m2 * 1.0e-24).ToString(format) + " Tm^2";
            if (abs >= 1.0e18)
                return (area_m2 * 1.0e-18).ToString(format) + " Gm^2";
            if (abs >= 1.0e12)
                return (area_m2 * 1.0e-12).ToString(format) + " Mm^2";
            if (abs >= 1.0e6)
                return (area_m2 * 1.0e-6).ToString(format) + " Km^2";
            return area_m2.ToString(format) + " m^2";
        }

        public static string VolumeLtr(double volume_m, string format = "0.###", bool fullSuffix = false)
        {
            double volLtr = volume_m * 1000;
            double abs = Math.Abs(volLtr);
            if (abs >= 1.0e18)
                return (volLtr * 1.0e-18).ToString(format) + (fullSuffix ? " exalitre" : "EL");
            if (abs >= 1.0e15)
                return (volLtr * 1.0e-15).ToString(format) + (fullSuffix ? " petalitre" : "PL");
            if (abs >= 1.0e12)
                return (volLtr * 1.0e-12).ToString(format) + (fullSuffix ? " teralitre" : "TL");
            if (abs >= 1.0e9)
                return (volLtr * 1.0e-9).ToString(format) + (fullSuffix ? " gigalitre" : "GL");
            if (abs >= 1.0e6)
                return (volLtr * 1.0e-6).ToString(format) + (fullSuffix ? " megalitre" : "ML");
            if (abs >= 1.0e3)
                return (volLtr * 1.0e-3).ToString(format) + (fullSuffix ? " kilolitre" : "KL");
            return volLtr.ToString(format) + " Ltr";
        }

        /// <summary>One astronomical unit in metres.</summary>
        public const double AuMetres = 149597870700.0;

        /// <summary>One light-second in metres.</summary>
        public const double LightSecondMetres = 299792458.0;

        public static string Distance(double length_m,  string format = "#,0.###")
        {

            string stringDistance = "0 m";
            double abslen = Math.Abs(length_m);
            double len;
            if (abslen > AuMetres * 0.1)
            {
                len = length_m / AuMetres;
                stringDistance = len.ToString(format) + " AU";
            }
            else if (abslen >= LightSecondMetres)
            {
                len = length_m / LightSecondMetres;
                stringDistance = len.ToString(format) + " ls";
            }
            else if (abslen > 1.0e3)
            {
                len = length_m * 0.001;
                stringDistance = len.ToString(format) + " Km";
            }
            else if (abslen > 0.1)
            {
                stringDistance = length_m.ToString(format) + " m";
            }
            else if (abslen > 0.001)
            {
                len = length_m * 100;
                stringDistance = len.ToString(format + "cm");
            }
            else
            {
                len = length_m * 1000;
                stringDistance = len.ToString(format + "mm");
            }

            return stringDistance;
        }

        public static string DistanceSmall(double length_nm,  string format = "0.###")
        {

            string stringDistance = "0 m";
            double abslen = Math.Abs(length_nm);
            double len;
            if (abslen > 1.0e9)
            {
                len = length_nm * 1.0e-9;
                stringDistance = len.ToString(format) + " m";
            }
            else if (abslen > 1.0e7)
            {
                len = length_nm * 1.0e-7;
                stringDistance = len.ToString(format) + " cm";
            }
            else if (abslen > 1.0e6)
            {
                len = length_nm * 1.0e-6;
                stringDistance = len.ToString(format) + " mm";
            }
            else if (abslen > 1.0e3)
            {
                len = length_nm * 0.001;
                stringDistance = len.ToString(format) + " um";
            }

            else
            {
                stringDistance = length_nm.ToString(format) + " nm";
            }


            return stringDistance;
        }
        public static string Velocity(double velocity_m, string format = "0.##")
        {
            string stringVelocity = " 0 m/s";
            if (velocity_m > 1.0e9)
            {
                velocity_m = velocity_m * 1.0e-9;
                stringVelocity = velocity_m.ToString(format) + " Gm/s";
            }
            else if (velocity_m > 1.0e6)
            {
                velocity_m = velocity_m * 1.0e-6;
                stringVelocity = velocity_m.ToString(format) + " Mm/s";
            }
            else if (velocity_m > 1.0e3)
            {
                velocity_m = velocity_m * 1.0e-3;
                stringVelocity = velocity_m.ToString(format) + " Km/s";
            }

            else { stringVelocity = velocity_m.ToString(format) + " m/s"; }

            return stringVelocity;
        }


        public static string Thrust(double thrust_n, string format = "0.00")
        {
            string stringThrust = " 0 KN";
            if (thrust_n > 1.0e9)
            {
                thrust_n = thrust_n * 1.0e-9;
                stringThrust = thrust_n.ToString(format) + " GN";
            }
            else if (thrust_n > 1.0e6)
            {
                thrust_n = thrust_n * 1.0e-6;
                stringThrust = thrust_n.ToString(format) + " MN";
            }
            else if (thrust_n > 1.0e3)
            {
                thrust_n = thrust_n * 1.0e-3;
                stringThrust = thrust_n.ToString(format) + " KN";
            }

            else { stringThrust = thrust_n.ToString(format) + " N"; }

            return stringThrust;
        }

    }
}