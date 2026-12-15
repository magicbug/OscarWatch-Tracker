using System.Buffers.Binary;
using OscarWatch.Core.Ssdv;
using OscarWatch.Core.Ssdv.Fec;

namespace OscarWatch.Tests.Ssdv;

public sealed class SsdvCoreTests
{
    // Golden vectors generated directly by the reference C binary fsphil/ssdv (encode + decode):
    // 1) 48x32 colour 4:2:0, G4DPZ, Image 42, Q4, Normal FEC (0x66), 3 packets (768 B)
    private static readonly byte[] ColorFecSsdv = Convert.FromBase64String(
        "VWYGEC0cKgAAAwIAAAAA5u1sfmxjnGf81tWln909ATjpVlbIxgFRhun4VtWNkDaq/fkjjvmrr4fS5GHxXvuPYxL20x5Xfbn+lWbS25X5eo9avajPa2Sq11KNwBPlj7x/AfTr0rDXxDdS3YitYVij5CM3zNx+nT6/WsYYGrOHuyt8v+HMpurWxPNFaOx0PnW1lD5lxKsa5wAep+g6nrXNnXt26Oxi6ZHmuP5D8uv5UrK7S7mdnLdWY5JP1PsKpNaAYZRhuh+la0cLTw95ylz+W3+Z1YvD0o8rm7tX9IRRC68fUYJzaLiKZKrtkgod3QRM00aGsnSyKGumSFODaFBtAlVmBhAtHCoAAQMCAAEAAz+5PPp9s/lyO8kg4KRAEj69vw61i3muXzObS3Agt16bTlznB5bjv6AcVPHbJF8+VPbGabJaIZ2fcBjBwD6Cqp4DDRerTNq1KlhoKUfj7+RQhszJyVOR7VdXTjbJ9oRGLr0BHBzx/WtLT7dZd5Bx075rRki3QMmF+XAz+NTUjCMuXmsTLEqVJ1Hvrb1MSFZZRlkH4A1qW2mRyDEhKn0ziobi7tdLXbPINxG4IOWP4fh16VBda5cM5a1iWNG+UMwy3Xr6dO2D9azdOcPfpO/Q+I0O7xffwayA88WTKiAD60hGh79bTvcbjwjB3r63OWFS9BFVZgYQLRwqAAIDAgT////rsc2FVbF35lot2z8tPoOMKWqfWGXW+2ThgpewnW5zPJmajwjVBusUUbKHYA2eY+wJyn+4RTbbxMHidxB9zlOcefpvaLVmy3QxEmfA7f5DTOkqXxgllrskoUJXcF0uM/xZWk/Ilcar1BFyRyDNXiOsyYo/eAX2m4SBojfQPY4TXDm6Lyh1Jos08dIngK2+Awyp6h/Y5VZ75GECFzAd7vO8GRoPiFWGa5TRMgfgjR7jbIlK/zjFtltEQWL3kP1O0xz5eu/oNeZL9LGS50BtNFk7YjZJG7WOK8hjMh/ucHJXKzHiN9QTud/iqGpJc29hIGrL");

    private static readonly byte[] ColorFecRefJpeg = Convert.FromBase64String(
        "/9j/4AAQSkZJRgABAQEASABIAAD/2wBDABAMDA4MChAODg4SEhAUGCgaGBYWGDIkJh4oOjQ+PDo0ODhASFxOQERYRjg4UG5SWGBiaGhoPk5yenBkeFxmaGT/2wBDARISEhYWFjAaGjBkQjhCZGRkZGRkZGRkZGRkZGRkZGRkZGRkZGRkZGRkZGRkZGRkZGRkZGRkZGRkZGRkZGRkZGT/wAARCAAgADADASIAAhEBAxEB/8QAHwAAAQUBAQEBAQEAAAAAAAAAAAECAwQFBgcICQoL/8QAtRAAAgEDAwIEAwUFBAQAAAF9AQIDAAQRBRIhMUEGE1FhByJxFDKBkaEII0KxwRVS0fAkM2JyggkKFhcYGRolJicoKSo0NTY3ODk6Q0RFRkdISUpTVFVWV1hZWmNkZWZnaGlqc3R1dnd4eXqDhIWGh4iJipKTlJWWl5iZmqKjpKWmp6ipqrKztLW2t7i5usLDxMXGx8jJytLT1NXW19jZ2uHi4+Tl5ufo6erx8vP09fb3+Pn6/8QAHwEAAwEBAQEBAQEBAQAAAAAAAAECAwQFBgcICQoL/8QAtREAAgECBAQDBAcFBAQAAQJ3AAECAxEEBSExBhJBUQdhcRMiMoEIFEKRobHBCSMzUvAVYnLRChYkNOEl8RcYGRomJygpKjU2Nzg5OkNERUZHSElKU1RVVldYWVpjZGVmZ2hpanN0dXZ3eHl6goOEhYaHiImKkpOUlZaXmJmaoqOkpaanqKmqsrO0tba3uLm6wsPExcbHyMnK0tPU1dbX2Nna4uPk5ebn6Onq8vP09fb3+Pn6/9oADAMBAAIRAxEAPwDm7Wx+bGOcZ/zW1aWf3T0BOOlWVsjGAVGG6fhW1Y2QNqr9+SOO+auvh9LkYfFe+49jEvbTHld9uf6VZtLblfl6j1q9qM9rZKrXUo3AE+WPvH8B9OvSsNfEN1LdiK1hWKPkIzfM3H6dPr9axhgas4e7K3y/4cym6tbE80Vo7HQ+dbWUPmXEqxrnAB6n6Dqetc2de3bo7GLpkea4/kPy6/lSsrtLuZ2ct1Zjkk/U+wqk1oBhlGG6H6VrRwtPD3nKXP5bf5nVi8PSjyubu1f0Oinn0+2fy5HeSQcFIgCR9e34daxbzXL5nNpbgQW69Npy5zg8tx39AOKnjtki+fKntjNNktEM7PuAxg4B9BRTwGGi9WmaVqVLDQUo/H38ihDZmTkqcj2q6unG2T7QiMXXoCODnj+taWn26y7yDjp3zWjJFugZML8uBn8ampGEZcvNYmWJUqTqPfW3qYkKyyjLIPwBrUttMjkGJCVPpnFQ3F3a6Wu2eQbiNwQcsfw/Dr0qC61y4Zy1rEsaN8oZhluvX06dsH61m6c4e/Sd/XY5sKq2LvzLRbtn/9k=");

    // 2) Same 48x32 colour image with packet 0 dropped (packets 1..2 only), decoded by fsphil/ssdv -d:
    private static readonly byte[] ColorPartialSsdv = Convert.FromBase64String(
        "VWYGEC0cKgABAwIAAQADP7k8+n2z+XI7ySDgpEASPr2/DrWLea5fM5tLcCC3XptOXOcHluO/oBxU8dskXz5U9sZpslohnZ9wGMHAPoKqngMNF6tM2rUqWGgpR+Pv5FCGzMnJU5HtV1dONsn2hEYuvQEcHPH9a0tPt1l3kHHTvmtGSLdAyYX5cDP41NSMIy5eaxMsSpUnUe+tvUxIVllGWQfgDWpbaZHIMSEqfTOKhuLu10tds8g3Ebgg5Y/h+HXpUF1rlwzlrWJY0b5QzDLdevp07YP1rN05w9+k79D4jQ7vF9/BrIDzxZMqIAPrSEaHv1tO9xuPCMHevrc5YVL0EVVmBhAtHCoAAgMCBP///+uxzYVVsXfmWi3bPy0+g4wpap9YZdb7ZOGCl7CdbnM8mZqPCNUG6xRRsodgDZ5j7AnKf7hFNtvEweJ3EH3OU5x5+m9otWbLdDESZ8Dt/kNM6SpfGCWWuyShQldwXS4z/FlaT8iVxqvUEXJHIM1eI6zJij94BfabhIGiN9A9jhNcObovKHUmizTx0ieArb4DDKnqH9jlVnvkYQIXMB3u87wZGg+IVYZrlNEyB+CNHuNsiUr/OMW2W0RBYveQ/U7THPl67+g15kv0sZLnQG00WTtiNkkbtY4ryGMyH+5wclcrMeI31BO53+Koaklzb2Egass=");

    private static readonly byte[] ColorPartialRefJpeg = Convert.FromBase64String(
        "/9j/4AAQSkZJRgABAQEASABIAAD/2wBDABAMDA4MChAODg4SEhAUGCgaGBYWGDIkJh4oOjQ+PDo0ODhASFxOQERYRjg4UG5SWGBiaGhoPk5yenBkeFxmaGT/2wBDARISEhYWFjAaGjBkQjhCZGRkZGRkZGRkZGRkZGRkZGRkZGRkZGRkZGRkZGRkZGRkZGRkZGRkZGRkZGRkZGRkZGT/wAARCAAgADADASIAAhEBAxEB/8QAHwAAAQUBAQEBAQEAAAAAAAAAAAECAwQFBgcICQoL/8QAtRAAAgEDAwIEAwUFBAQAAAF9AQIDAAQRBRIhMUEGE1FhByJxFDKBkaEII0KxwRVS0fAkM2JyggkKFhcYGRolJicoKSo0NTY3ODk6Q0RFRkdISUpTVFVWV1hZWmNkZWZnaGlqc3R1dnd4eXqDhIWGh4iJipKTlJWWl5iZmqKjpKWmp6ipqrKztLW2t7i5usLDxMXGx8jJytLT1NXW19jZ2uHi4+Tl5ufo6erx8vP09fb3+Pn6/8QAHwEAAwEBAQEBAQEBAQAAAAAAAAECAwQFBgcICQoL/8QAtREAAgECBAQDBAcFBAQAAQJ3AAECAxEEBSExBhJBUQdhcRMiMoEIFEKRobHBCSMzUvAVYnLRChYkNOEl8RcYGRomJygpKjU2Nzg5OkNERUZHSElKU1RVVldYWVpjZGVmZ2hpanN0dXZ3eHl6goOEhYaHiImKkpOUlZaXmJmaoqOkpaanqKmqsrO0tba3uLm6wsPExcbHyMnK0tPU1dbX2Nna4uPk5ebn6Onq8vP09fb3+Pn6/9oADAMBAAIRAxEAPwAooooAKKKKACiiigC5PPp9s/lyO8kg4KRAEj69vw61i3muXzObS3Agt16bTlznB5bjv6AcVPHbJF8+VPbGabJaIZ2fcBjBwD6Cqp4DDRerTNq1KlhoKUfj7+RQhszJyVOR7VdXTjbJ9oRGLr0BHBzx/WtLT7dZd5Bx075rRki3QMmF+XAz+NTUjCMuXmsTLEqVJ1Hvrb1MSFZZRlkH4A1qW2mRyDEhKn0ziobi7tdLXbPINxG4IOWP4fh16VBda5cM5a1iWNG+UMwy3Xr6dO2D9azdOcPfpO/rsc2FVbF35lot2z//2Q==");

    // 3) 48x32 colour 4:2:0, MM9SQL, Image 7, Q6, No-FEC (0x67), 5 packets (1280 B)
    private static readonly byte[] ColorNoFecSsdv = Convert.FromBase64String(
        "VWedSeKqBwAAAwIQAAAA+bvC/gciXyhHhgu4HHbI/z+Ve1eFfB4xauAVWRgoG3Jzu/+tiukg8FNYostvHtuGIUnAO5cHjngcgenT3r2jwR4MV/DtrdHhwHaNtucMGbBx+Gce1dOd5HaHPaybtvbo/OO/r8mcuR8SWxcsNfWMXJ9rJpfek9dLarU8U8Z+EjENKY4cxeYSoGNwOzofp/Wuh8K+HWMlqPs4HmqCPm4HGTmu6+Imt+HfBkFrN4j1CM3CIzixjAM8gIOCqKeAdhG44XPBIrw+2/aF8Rap4mXTvDulW+madl47aacCW4Kruww/gXKBVKkPjJ+Y8Eebx1TPFFVnnUniqgcAAQMCEDgAAoXg7McVg+WjW9nFJttx5k9W7p3k36LZK9tdfMxNTM834jdfD03yVZQipSfKlpGOul3ZaaJu+m+h9oGs+H/BmmLqGu6hDYwMxWNHyZJCCudiAFmA3LnAOMjpya+b3+O4nNxY+D9OJMe5TqV6nBAyMxReuCrBnx3BSprmC6udQa5ubq4uWmCmSa4dpHkcDAyzZJ+VVHX+EVxVz4SWIxTwR7bjASQ4z8nJPH0wfwrbKuGsFkXNjcTiHjJOy5GuSPXW95t2v1TT7I6OJ8jy7D/VpYyXtJUuZy193Xl2Wje3VpNJ6I+iNc1zwP4cujZX192qAmBVZ51J4qoHAAIDAhCoAAR3V9qKErJaaWqyvEASDuJ+UEEFSud3I47jxfxf8cfGU12/hnQo10XQYiojNuzNcyFgrndONvO8tjYqfKcHdjJ3dO8NWumFbvzIZAf3ezeBjvnPfp09/aql/4UtZNXnuvNVfK2ybEYYbao4znj0zz1qsDwTkGHqXqzjUaV05Si0mnuley30bu10Z2ZplmWcO4aOIw0W8TzJSk9fdabdl8Nm0nrdpxVmuv/x7R/CEl+A728odcAqEICjnqMccc120Hw8fw7aHXLS2mku4ADGkqEo28hTkAAn5WPcdvpXpPw/0CDUzdujhWbYMMwYHO6H5GzPVWedSeKqBwADAwIQTAAFHt2Ht0r0G/0zztHuLPZCPJ2x785zhhzjt0zjmqx9HCUa/sViXFXV1GzVtL3d93ez8rHdW4ipV8rlj5JObjJwk73Uo3s12asmrq10f6ukQ6lqSB5rNQoOMojAZwOByecGvTvDnw0stRXy755YJCSShZVIHHOCOB71jeIfFXhv4XwfZtav4xcMn2iO2jO6eThsBYwTgEow3HC5OCRWJ4o+OOvT3Ms3hvT4LC0mAt45p0EtwMOSGGSUXKgKV2tjJ+Y8EcNXAYvDWxWWTdS90lK0Ytaa3V27Xvomedw3TzbirneJp3hG3NKTaSvdOz3lFotW6FVnnUniqgcABAMCFP///7Je6mctPoOMKWqfWGXW+2ThgpewnW5zPJmajwjVBusUUbKHYA2eY+wJyn+4RTbbxMHidxB9zlOcefpvaLVmy3QxEmfA7f5DTOkqXxgllrskoUJXcF0uM/xZWk/Ilcar1BFyRyDNXiOsyYo/eAX2m4SBojfQPY4TXDm6Lyh1Jos08dIngK2+Awyp6h/Y5VZ75GECFzAd7vO8GRoPiFWGa5TRMgfgjR7jbIlK/zjFtltEQWL3kP1O0xz5eu/oNeZL9LGS50BtfsPMaarfmKUWO6Qhwtfw3a6zfNnaz0gVRitUkfLHoE3eoyxJCr/4heqrA9g=");

    private static readonly byte[] ColorNoFecRefJpeg = Convert.FromBase64String(
        "/9j/4AAQSkZJRgABAQEASABIAAD/2wBDAAQDAwQDAwQEBAQFBQQGBwsHBwYGBw4KCwgLEA8RERAPEBASFBoWEhMZFBAQFh8XGRsbHR0dERYgIh8cIhodHRz/2wBDAQUFBQYGBg0HBw0cEhASHBwcHBwcHBwcHBwcHBwcHBwcHBwcHBwcHBwcHBwcHBwcHBwcHBwcHBwcHBwcHBwcHBz/wAARCAAgADADASIAAhEBAxEB/8QAHwAAAQUBAQEBAQEAAAAAAAAAAAECAwQFBgcICQoL/8QAtRAAAgEDAwIEAwUFBAQAAAF9AQIDAAQRBRIhMUEGE1FhByJxFDKBkaEII0KxwRVS0fAkM2JyggkKFhcYGRolJicoKSo0NTY3ODk6Q0RFRkdISUpTVFVWV1hZWmNkZWZnaGlqc3R1dnd4eXqDhIWGh4iJipKTlJWWl5iZmqKjpKWmp6ipqrKztLW2t7i5usLDxMXGx8jJytLT1NXW19jZ2uHi4+Tl5ufo6erx8vP09fb3+Pn6/8QAHwEAAwEBAQEBAQEBAQAAAAAAAAECAwQFBgcICQoL/8QAtREAAgECBAQDBAcFBAQAAQJ3AAECAxEEBSExBhJBUQdhcRMiMoEIFEKRobHBCSMzUvAVYnLRChYkNOEl8RcYGRomJygpKjU2Nzg5OkNERUZHSElKU1RVVldYWVpjZGVmZ2hpanN0dXZ3eHl6goOEhYaHiImKkpOUlZaXmJmaoqOkpaanqKmqsrO0tba3uLm6wsPExcbHyMnK0tPU1dbX2Nna4uPk5ebn6Onq8vP09fb3+Pn6/9oADAMBAAIRAxEAPwD5u8L+ByJfKEeGC7gcdsj/AD+Ve1eFfB4xauAVWRgoG3Jzu/8ArYrpIPBTWKLLbx7bhiFJwDuXB454HIHp0969o8EeDFfw7a3R4cB2jbbnDBmwcfhnHtXTneR2hz2sm7b26Pzjv6/JnLkfElsXLDX1jFyfayaX3pPXS2q1PFPGfhIxDSmOHMXmEqBjcDs6H6f1rofCvh1jJaj7OB5qgj5uBxk5ruviJrfh3wZBazeI9QjNwiM4sYwDPICDgqingHYRuOFzwSK8Ptv2hfEWqeJl07w7pVvpmnZeO2mnAluCq7sMP4FygVSpD4yfmPBHm4Xg7McVg+WjW9nFJttx5k9W7p3k36LZK9tdfMxNTM834jdfD03yVZQipSfKlpGOul3ZaaJu+m+h9BjWfD/gzTF1DXdQhsYGYrGj5MkhBXOxACzAblzgHGR05NfN7/HcTm4sfB+nEmPcp1K9TggZGYovXBVgz47gpU1zBdXOoNc3N1cXLTBTJNcO0jyOBgZZsk/Kqjr/AAiuKufCSxGKeCPbcYCSHGfk5J4+mD+Fd+VcNYLIubG4nEPGSdlyNckeut7zbtfqmn2R9LxPkeXYf6tLGS9pKlzOWvu68uy0b26tJpPRH0RrmueB/Dl0bK+u7q+1FCVktNLVZXiAJB3E/KCCCpXO7kcdx4v4v+OPjKa7fwzoUa6LoMRURm3ZmuZCwVzunG3neWxsVPlODuxk7uneGrXTCt35kMgP7vZvAx3znv06e/tVS/8AClrJq8915qr5W2TYjDDbVHGc8emeetVgeCcgw9S9WcajSunKUWk090r2W+jd2ujOzNMsyzh3DRxGGi3ieZKUnr7rTbsvhs2k9btOKs114PR/CEl+A728odcAqEICjnqMccc120Hw8fw7aHXLS2mku4ADGkqEo28hTkAAn5WPcdvpXpPw/wBAg1M3bo4Vm2DDMGBzuHt2Ht0r0G/0zztHuLPZCPJ2x785zhhzjt0zjmscfRwlGv7FYlxV1dRs1bS93fd3s/KxjW4ipV8rlj5JObjJwk73Uo3s12asmrq10eLaRDqWpIHms1Cg4yiMBnA4HJ5wa9O8OfDSy1FfLvnlgkJJKFlUgcc4I4HvWN4h8VeG/hfB9m1q/jFwyfaI7aM7p5OGwFjBOASjDccLk4JFYnij4469PcyzeG9PgsLSYC3jmnQS3Aw5IYZJRcqApXa2Mn5jwR59XAYvDWxWWTdS90lK0Ytaa3V27XvomeBw3TzbirneJp3hG3NKTaSvdOz3lsl7qZ//2Q==");

    // 4) 48x32 monochrome (zero chroma), ISS01, Image 9, Q3, Normal FEC (0x66), 2 packets (512 B)
    private static readonly byte[] MonoFecSsdv = Convert.FromBase64String(
        "VWYAT+cWCQAAAwI4AAAAwbO26cVvWdt04qCztunFb9nbdOKAJbaFI4zJIwVFG5mY4AA7muR13Vv7YvFjt2cWcXCA8B2/v4/QZ/TJrR8Tax/zC7Kb1Fyy/+gZ/PP4D1FY9nbdOKAJ7O26cVvWdt04qGztunFazyQ6dZSXlxkRRjJ2jJPOAB+OBQBTs7bpxRrurf2PZrHbshvJeEB5KL/fx+gz+uDVq7uotI057yVd23ARMgF2PQf1+gNcNulvryW6nOZJWLHrgewz2HQUAFnbdOK3rO26cVBZ23Tit94dovk/HxX1WgVdnMtD77/3QUHGeP5n1XDzhNl01dgAxM3b/lVmAE/nFgkAAQMCPAYABeztunFAH922hSOMySMFRRuZmOAAO5rkdd1b+2LxY7dnFnFwgPAdv7+P0Gf0ya0fE2sf8wuym9Rcsv/oGfzz+A9RWPZ23TigDy0+g4wpap9YZdb7ZOGCl7CdbnM8mZqPCNUG6xRRsodgDZ5j7AnKf7hFNtvEweJ3EH3OU5x5+m9otWbLdDESZ8Dt/kNM6SpfGCWWuyShQldwXS4z/FlaT8iVxqvUEXJHIM1eI6zJij94BfabhIGiN9A9jhNcObovKHUmizTx0ieArb4DDKlEGKkoVQyby3/yRfJ0jseQ+TbsBiyrrHbPuv+vIruuvTXBEk0=");

    private static readonly byte[] MonoFecRefJpeg = Convert.FromBase64String(
        "/9j/4AAQSkZJRgABAQEASABIAAD/2wBDABMODhAODBMQEBAVFRMXHC4eHBoaHDoqLCMuQzxIRkM8QUFKVGtaSk9mUUFBXYBfZm9yeXl5SFqEjoJ0i2t2eXT/2wBDARUVFRoaGjgeHjh0TUFNdHR0dHR0dHR0dHR0dHR0dHR0dHR0dHR0dHR0dHR0dHR0dHR0dHR0dHR0dHR0dHR0dHT/wAARCAAgADADASIAAhEBAxEB/8QAHwAAAQUBAQEBAQEAAAAAAAAAAAECAwQFBgcICQoL/8QAtRAAAgEDAwIEAwUFBAQAAAF9AQIDAAQRBRIhMUEGE1FhByJxFDKBkaEII0KxwRVS0fAkM2JyggkKFhcYGRolJicoKSo0NTY3ODk6Q0RFRkdISUpTVFVWV1hZWmNkZWZnaGlqc3R1dnd4eXqDhIWGh4iJipKTlJWWl5iZmqKjpKWmp6ipqrKztLW2t7i5usLDxMXGx8jJytLT1NXW19jZ2uHi4+Tl5ufo6erx8vP09fb3+Pn6/8QAHwEAAwEBAQEBAQEBAQAAAAAAAAECAwQFBgcICQoL/8QAtREAAgECBAQDBAcFBAQAAQJ3AAECAxEEBSExBhJBUQdhcRMiMoEIFEKRobHBCSMzUvAVYnLRChYkNOEl8RcYGRomJygpKjU2Nzg5OkNERUZHSElKU1RVVldYWVpjZGVmZ2hpanN0dXZ3eHl6goOEhYaHiImKkpOUlZaXmJmaoqOkpaanqKmqsrO0tba3uLm6wsPExcbHyMnK0tPU1dbX2Nna4uPk5ebn6Onq8vP09fb3+Pn6/9oADAMBAAIRAxEAPwDBs7bpxW9Z23TioLO26cVv2dt04oAltoUjjMkjBUUbmZjgADua5HXdW/ti8WO3ZxZxcIDwHb+/j9Bn9MmtHxNrH/MLspvUXLL/AOgZ/PP4D1FY9nbdOKAJ7O26cVvWdt04qGztunFazyQ6dZSXlxkRRjJ2jJPOAB+OBQBTs7bpxRrurf2PZrHbshvJeEB5KL/fx+gz+uDVq7uotI057yVd23ARMgF2PQf1+gNcNulvryW6nOZJWLHrgewz2HQUAFnbdOK3rO26cVBZ23Tit+ztunFAEttCkcZkkYKijczMcAAdzXI67q39sXix27OLOLhAeA7f38foM/pk1o+JtY/5hdlN6i5Zf/QM/nn8B6iseztunFAH/9k=");

    [Fact]
    public void CallsignCodec_round_trips_valid_callsigns_and_rejects_overflow()
    {
        Assert.Equal("G4DPZ", SsdvCallsignCodec.Decode(SsdvCallsignCodec.Encode("G4DPZ")));
        Assert.Equal("G4DPZ", SsdvCallsignCodec.Decode(SsdvCallsignCodec.Encode("g4dpz")));
        Assert.Equal("MM9SQL", SsdvCallsignCodec.Decode(SsdvCallsignCodec.Encode("MM9SQL")));
        Assert.Equal("ISS01", SsdvCallsignCodec.Decode(SsdvCallsignCodec.Encode("ISS01")));
        Assert.Equal("ABCDEF", SsdvCallsignCodec.Decode(SsdvCallsignCodec.Encode("ABCDEFGH"))); // truncated to 6
        Assert.Equal("", SsdvCallsignCodec.Decode(0));
        Assert.Equal("", SsdvCallsignCodec.Decode(SsdvCallsignCodec.MaxValidCode + 1));
    }

    [Fact]
    public void CcsdsReedSolomon255_matches_fsphil_ssdv_parity_and_corrects_up_to_16_errors()
    {
        // Verify exact parity match against fsphil/ssdv golden packet 0.
        var pkt = ColorFecSsdv[..256];
        var computedParity = new byte[CcsdsReedSolomon255.ParityLength];
        CcsdsReedSolomon255.Encode(pkt.AsSpan(1, 223), computedParity);
        Assert.Equal(pkt[224..256], computedParity);

        // Corrupt 16 distinct bytes across header, payload, CRC, and parity -> must repair 100%.
        var corrupted = pkt.AsSpan(1, 255).ToArray();
        int[] errorPositions = [0, 5, 11, 20, 44, 77, 100, 128, 155, 180, 201, 219, 222, 224, 240, 254];
        foreach (var pos in errorPositions)
            corrupted[pos] ^= 0xA5;

        var repairedCount = CcsdsReedSolomon255.Decode(corrupted);
        Assert.Equal(16, repairedCount);
        Assert.Equal(pkt[1..256], corrupted);

        // Corrupt 17 distinct bytes -> must return -1 and leave codeword untouched.
        var uncorrectable = pkt.AsSpan(1, 255).ToArray();
        for (var i = 0; i < 17; i++)
            uncorrectable[i * 12] ^= 0x5A;
        var before = (byte[])uncorrectable.Clone();
        Assert.Equal(-1, CcsdsReedSolomon255.Decode(uncorrectable));
        Assert.Equal(before, uncorrectable);
    }

    [Fact]
    public void CcsdsReedSolomon255_supports_shortened_and_dual_basis_codewords()
    {
        const int pad = 40;
        var data = new byte[CcsdsReedSolomon255.MaxDataLength - pad];
        for (var i = 0; i < data.Length; i++)
            data[i] = (byte)((i * 37 + 13) & 0xFF);

        // Shortened conventional
        var codeword = new byte[CcsdsReedSolomon255.BlockLength - pad];
        Buffer.BlockCopy(data, 0, codeword, 0, data.Length);
        CcsdsReedSolomon255.Encode(data, codeword.AsSpan(data.Length, 32), pad);
        var original = (byte[])codeword.Clone();

        for (var i = 0; i < 12; i++)
            codeword[i * 15] ^= (byte)(0x11 + i);
        Assert.Equal(12, CcsdsReedSolomon255.Decode(codeword, pad));
        Assert.Equal(original, codeword);

        // Full-length CCSDS dual-basis
        var dualWord = new byte[CcsdsReedSolomon255.BlockLength];
        for (var i = 0; i < CcsdsReedSolomon255.MaxDataLength; i++)
            dualWord[i] = (byte)((i * 19 + 5) & 0xFF);
        CcsdsReedSolomon255.EncodeDualBasis(dualWord.AsSpan(0, 223), dualWord.AsSpan(223, 32));
        var dualOriginal = (byte[])dualWord.Clone();

        for (var i = 0; i < 16; i++)
            dualWord[i * 15] ^= 0xFF;
        Assert.Equal(16, CcsdsReedSolomon255.DecodeDualBasis(dualWord));
        Assert.Equal(dualOriginal, dualWord);
    }

    [Fact]
    public void PacketParser_repairs_corrupted_fec_packet_including_sync_and_type_bytes()
    {
        var raw = ColorFecSsdv[..256].ToArray();
        // Flip sync byte (0), packet type byte (1), and 16 payload/CRC/parity bytes (indices 10..250).
        // Because TryParsePacket restores sync/type before RS decoding (matching fsphil/ssdv),
        // all 16 remaining byte errors in bytes 2..255 are repaired by RS(255,223).
        raw[0] = 0x00;
        raw[1] = 0xFF;
        for (var i = 0; i < 16; i++)
            raw[10 + i * 15] ^= 0x3C;

        Assert.True(SsdvPacketParser.TryParsePacket(raw, out var packet));
        Assert.NotNull(packet);
        Assert.Equal(16, packet.CorrectedErrors);
        Assert.Equal(SsdvPacketType.NormalFec, packet.Header.Type);
        Assert.Equal("G4DPZ", packet.Header.Callsign);
        Assert.Equal(42, packet.Header.ImageId);
        Assert.Equal(0, packet.Header.PacketId);
        Assert.Equal(48, packet.Header.WidthPixels);
        Assert.Equal(32, packet.Header.HeightPixels);
        Assert.Equal(4, packet.Header.Quality);
        Assert.Equal(ColorFecSsdv[..256], packet.RawBytes);
    }

    [Fact]
    public void PacketParser_extracts_packets_from_noisy_and_sync_padded_stream()
    {
        var stream = new List<byte>();
        stream.AddRange([0x00, 0xFF, 0x55, 0x55, 0x55]); // garbage + sync padding
        stream.AddRange(ColorFecSsdv[..256]);
        stream.AddRange([0x12, 0x34, 0x55, 0x66, 0x99]); // false sync + garbage
        stream.AddRange(ColorFecSsdv[256..512]);
        stream.AddRange([0x55]);
        stream.AddRange(ColorFecSsdv[512..768]);

        var extracted = new List<SsdvPacket>();
        var count = SsdvPacketParser.ExtractPackets(stream.ToArray(), extracted);

        Assert.Equal(3, count);
        Assert.Equal([0, 1, 2], extracted.Select(p => (int)p.Header.PacketId).ToArray());
    }

    [Fact]
    public void PacketParser_extracts_rs_damaged_sync_and_type_packet_after_non_packet_sized_prefix()
    {
        // 1 noise byte + valid packet 0 (offset 1..256) + packet 1 (offset 257..512) with sync, type, and 2 payload bytes corrupted.
        var damagedPacket1 = (byte[])ColorFecSsdv[256..512].Clone();
        damagedPacket1[0] ^= 0xFF; // corrupt 0x55 sync byte
        damagedPacket1[1] ^= 0xFF; // corrupt 0x66 type byte
        damagedPacket1[40] ^= 0x5A;
        damagedPacket1[120] ^= 0xA5;

        var stream = new List<byte> { 0x99 };
        stream.AddRange(ColorFecSsdv[..256]);
        stream.AddRange(damagedPacket1);

        var extracted = new List<SsdvPacket>();
        var count = SsdvPacketParser.ExtractPackets(stream.ToArray(), extracted, out var consumed);

        Assert.Equal(2, count);
        Assert.Equal(1 + 512, consumed);
        Assert.Equal([0, 1], extracted.Select(p => (int)p.Header.PacketId).ToArray());
        Assert.Equal(2, extracted[1].CorrectedErrors);
        Assert.Equal(ColorFecSsdv[256..512], extracted[1].RawBytes);
    }

    [Fact]
    public void JpegReconstructor_matches_fsphil_ssdv_reference_byte_for_byte()
    {
        AssertExactReferenceDecode(ColorFecSsdv, ColorFecRefJpeg, expectedCallsign: "G4DPZ", expectedImageId: 42, expectedPackets: 3);
        AssertExactReferenceDecode(ColorNoFecSsdv, ColorNoFecRefJpeg, expectedCallsign: "MM9SQL", expectedImageId: 7, expectedPackets: 5);
        AssertExactReferenceDecode(MonoFecSsdv, MonoFecRefJpeg, expectedCallsign: "ISS01", expectedImageId: 9, expectedPackets: 2);
        AssertExactReferenceDecode(ColorPartialSsdv, ColorPartialRefJpeg, expectedCallsign: "G4DPZ", expectedImageId: 42, expectedPackets: 2);
    }

    [Fact]
    public void ImageSession_handles_out_of_order_duplicates_and_missing_eoi_cleanly()
    {
        var packets = new List<SsdvPacket>();
        Assert.Equal(3, SsdvPacketParser.ExtractPackets(ColorFecSsdv, packets));

        var session = new SsdvImageSession(new SsdvImageKey("G4DPZ", 42));
        // Feed out of order with duplicates.
        Assert.True(session.AddPacket(packets[2]));
        Assert.True(session.AddPacket(packets[0]));
        Assert.False(session.AddPacket(packets[2])); // duplicate ignored
        Assert.True(session.AddPacket(packets[1]));

        Assert.True(session.IsComplete);
        Assert.True(session.HasEoi);
        Assert.Equal(3, session.EstimatedTotalPackets);
        Assert.Equal(ColorFecRefJpeg, session.ReconstructJpeg());

        // Export raw packets and re-parse -> identical bytes.
        var exported = session.ExportRawPackets();
        Assert.Equal(ColorFecSsdv, exported);

        // Partial image missing EOI packet still produces a valid baseline JPEG (SOI..EOI).
        var partialSession = new SsdvImageSession(new SsdvImageKey("G4DPZ", 42));
        partialSession.AddPacket(packets[0]);
        partialSession.AddPacket(packets[1]);
        Assert.False(partialSession.HasEoi);
        var partialJpeg = partialSession.ReconstructJpeg();
        Assert.True(partialJpeg.Length > 600);
        Assert.Equal(0xFF, partialJpeg[0]);
        Assert.Equal(0xD8, partialJpeg[1]);
        Assert.Equal(0xFF, partialJpeg[^2]);
        Assert.Equal(0xD9, partialJpeg[^1]);
    }

    [Fact]
    public void Gf64k_satisfies_field_identities()
    {
        var a = new Gf64k(87, 34);
        var b = new Gf64k(153, 221);
        Assert.Equal(a, (a / b) * b);
        Assert.Equal(a, (a / new Gf64k(13, 0)) * new Gf64k(13, 0));
        Assert.Equal(a, (a / new Gf64k(0, 174)) * new Gf64k(0, 174));

        // Frobenius endomorphism in characteristic 2: (a + b)^2 = a^2 + b^2
        Assert.Equal((a + b) * (a + b), (a * a) + (b * b));

        // Quadratic generator y satisfies y^2 + x^3*y + 1 = 0
        var y = new Gf64k(1, 0);
        Assert.Equal(Gf64k.Zero, (y * y) + (new Gf64k(0, 8) * y) + Gf64k.One);
    }

    [Fact]
    public void ErasureFecCodec_recovers_missing_standard_nofec_packets_and_reconstructs_exact_jpeg()
    {
        // Split 5-packet No-FEC image (k = 5) into systematic packets.
        var k = ColorNoFecSsdv.Length / 256;
        Assert.Equal(5, k);
        var systematic = Enumerable.Range(0, k)
            .Select(i => ColorNoFecSsdv[(i * 256)..((i + 1) * 256)])
            .ToArray();

        // Generate 4 erasure FEC repair packets (IDs 5, 6, 7, 8).
        var fec5 = SsdvErasureFecCodec.EncodePacket(systematic, 5, SsdvErasurePacketFormat.StandardNoFec256);
        var fec6 = SsdvErasureFecCodec.EncodePacket(systematic, 6, SsdvErasurePacketFormat.StandardNoFec256);
        var fec7 = SsdvErasureFecCodec.EncodePacket(systematic, 7, SsdvErasurePacketFormat.StandardNoFec256);
        var fec8 = SsdvErasureFecCodec.EncodePacket(systematic, 8, SsdvErasurePacketFormat.StandardNoFec256);

        // Keep ONLY 2 systematic packets (1 and 3 — dropping packet 0, packet 2, AND the EOI packet 4!)
        // plus 3 FEC repair packets (5, 7, 8) out of order with a duplicate and a bad-CRC packet.
        var badCrc = (byte[])fec6.Clone();
        badCrc[50] ^= 0xFF;

        byte[][] received = [fec8, systematic[3], badCrc, fec5, systematic[1], fec7, fec5];

        var status = SsdvErasureFecCodec.TryDecode(
            received,
            SsdvErasurePacketFormat.StandardNoFec256,
            out var recovered);

        Assert.Equal(SsdvErasureDecodeStatus.Ok, status);
        Assert.Equal(k, recovered.Length);
        for (var i = 0; i < k; i++)
            Assert.Equal(systematic[i], recovered[i]);

        // Feed recovered packets into SsdvPacketParser + SsdvJpegReconstructor -> exact golden JPEG!
        var parsed = new List<SsdvPacket>();
        foreach (var raw in recovered)
        {
            Assert.True(SsdvPacketParser.TryParsePacket(raw, out var pkt));
            parsed.Add(pkt!);
        }

        Assert.Equal(ColorNoFecRefJpeg, SsdvJpegReconstructor.Reconstruct(parsed));
    }

    [Fact]
    public void ErasureFecCodec_recovers_longjiang2_218_byte_packets_and_converts_to_standard()
    {
        // Build 3 valid 218-byte Longjiang-2 systematic packets from the 3-packet golden FEC payloads
        // (each has 205 JPEG payload bytes = exact Longjiang-2 payload size!).
        var lj2Systematic = new byte[3][];
        for (var i = 0; i < 3; i++)
        {
            var src = ColorFecSsdv.AsSpan(i * 256, 256);
            var lj2 = new byte[218];
            // Copy bytes 6..219 (image_id..payload[204], 214 bytes) into lj2[0..213].
            src.Slice(6, 214).CopyTo(lj2.AsSpan(0, 214));
            var crc = SsdvCrc32.ComputeLongjiang2(lj2.AsSpan(0, 214));
            BinaryPrimitives.WriteUInt32BigEndian(lj2.AsSpan(214, 4), crc);
            lj2Systematic[i] = lj2;
        }

        // Generate 2 repair packets (IDs 3 and 4), drop systematic packets 0 and 2!
        var fec3 = SsdvErasureFecCodec.EncodePacket(lj2Systematic, 3, SsdvErasurePacketFormat.Longjiang218);
        var fec4 = SsdvErasureFecCodec.EncodePacket(lj2Systematic, 4, SsdvErasurePacketFormat.Longjiang218);

        var status = SsdvErasureFecCodec.TryDecode(
            [fec4, lj2Systematic[1], fec3],
            SsdvErasurePacketFormat.Longjiang218,
            out var recovered);

        Assert.Equal(SsdvErasureDecodeStatus.Ok, status);
        Assert.Equal(3, recovered.Length);
        for (var i = 0; i < 3; i++)
            Assert.Equal(lj2Systematic[i], recovered[i]);

        // Convert recovered 218-byte Longjiang-2 packets to standard 256-byte Normal-FEC SSDV packets
        // and verify both exact JPEG reconstruction and 256-byte .ssdv archive re-import!
        var converted = new List<SsdvPacket>();
        var archiveBytes = new List<byte>(3 * 256);
        for (var i = 0; i < 3; i++)
        {
            Assert.True(SsdvErasureFecCodec.TryConvertLongjiang2ToStandardPacket(
                recovered[i],
                "G4DPZ",
                out var stdPkt,
                isErasureRecovered: i != 1));
            Assert.NotNull(stdPkt);
            Assert.Equal(SsdvPacket.StandardPacketSize, stdPkt!.RawBytes.Length);
            Assert.Equal(SsdvPacketType.NormalFec, stdPkt.Header.Type);
            converted.Add(stdPkt);
            archiveBytes.AddRange(stdPkt.RawBytes);
        }

        var reimported = new List<SsdvPacket>();
        Assert.Equal(3, SsdvPacketParser.ExtractPackets(archiveBytes.ToArray(), reimported));
        Assert.Equal(ColorFecRefJpeg, SsdvJpegReconstructor.Reconstruct(reimported));

        Assert.Equal(ColorFecRefJpeg, SsdvJpegReconstructor.Reconstruct(converted));
    }

    [Fact]
    public void SsdvImageSession_IsComplete_requires_every_packet_id_through_eoi()
    {
        Assert.True(SsdvPacketParser.TryParsePacket(ColorFecSsdv.AsSpan(0, 256), out var pkt0));
        Assert.True(SsdvPacketParser.TryParsePacket(ColorFecSsdv.AsSpan(256, 256), out var pkt1));
        Assert.True(SsdvPacketParser.TryParsePacket(ColorFecSsdv.AsSpan(512, 256), out var pkt2Eoi));

        // Craft a valid synthetic packet with ID 3 (beyond EOI ID 2).
        var raw3 = ColorFecSsdv[512..768].ToArray();
        raw3[7] = 0;
        raw3[8] = 3;
        raw3[11] = (byte)(raw3[11] & ~0x04); // clear EOI flag
        var crc3 = SsdvCrc32.Compute(raw3.AsSpan(1, 219));
        BinaryPrimitives.WriteUInt32BigEndian(raw3.AsSpan(220, 4), crc3);
        CcsdsReedSolomon255.Encode(raw3.AsSpan(1, 223), raw3.AsSpan(224, 32));
        Assert.True(SsdvPacketParser.TryParsePacket(raw3, out var pkt3));

        var session = new SsdvImageSession(new SsdvImageKey(pkt0!.Header.Callsign, pkt0.Header.ImageId));
        session.AddPacket(pkt0);
        session.AddPacket(pkt2Eoi!);
        session.AddPacket(pkt3!);

        // Has 3 packets (>= EOI + 1), but ID 1 is still missing -> must NOT report complete!
        Assert.False(session.IsComplete);

        session.AddPacket(pkt1!);
        Assert.True(session.IsComplete);
    }

    [Fact]
    public void SsdvPacketParser_ExtractPackets_recovers_aligned_packet_with_corrupted_sync_and_type()
    {
        var damaged = ColorFecSsdv[..512].ToArray();
        // Corrupt BOTH sync (0x55 -> 0x00) and type (0x66 -> 0xFF) on aligned packet 0 and packet 1.
        damaged[0] = 0x00;
        damaged[1] = 0xFF;
        damaged[256] = 0xAA;
        damaged[257] = 0x00;

        var extracted = new List<SsdvPacket>();
        Assert.Equal(2, SsdvPacketParser.ExtractPackets(damaged, extracted));
        Assert.Equal(ColorFecSsdv[..256], extracted[0].RawBytes);
        Assert.Equal(ColorFecSsdv[256..512], extracted[1].RawBytes);
    }

    [Fact]
    public void ErasureFecCodec_and_Parser_reject_repair_packets_with_id_below_k()
    {
        // Build 2 valid StandardNoFec256 systematic packets (IDs 0 and 1, EOI on ID 1).
        var sys0 = ColorNoFecSsdv[..256].ToArray();
        var sys1 = ColorNoFecSsdv[256..512].ToArray();

        // Craft a CRC-valid repair packet claiming k = 2 but with PacketId = 0 (< k).
        var badRepair = SsdvErasureFecCodec.EncodePacket([sys0, sys1], 2, SsdvErasurePacketFormat.StandardNoFec256);
        BinaryPrimitives.WriteUInt16BigEndian(badRepair.AsSpan(7, 2), 0); // PacketId = 0 < k (2)
        BinaryPrimitives.WriteUInt32BigEndian(badRepair.AsSpan(252, 4), SsdvCrc32.Compute(badRepair.AsSpan(1, 251)));

        var status = SsdvErasureFecCodec.TryDecode(
            [badRepair, sys1],
            SsdvErasurePacketFormat.StandardNoFec256,
            out var recovered);
        Assert.Equal(SsdvErasureDecodeStatus.InconsistentMetadata, status);
        Assert.Empty(recovered);
        Assert.False(SsdvPacketParser.TryParsePacket(badRepair, out _));

        // Also reject repair packets with k == 0 or EOI set.
        var badZeroK = SsdvErasureFecCodec.EncodePacket([sys0, sys1], 2, SsdvErasurePacketFormat.StandardNoFec256);
        BinaryPrimitives.WriteUInt16BigEndian(badZeroK.AsSpan(9, 2), 0); // k = 0
        BinaryPrimitives.WriteUInt32BigEndian(badZeroK.AsSpan(252, 4), SsdvCrc32.Compute(badZeroK.AsSpan(1, 251)));
        Assert.False(SsdvPacketParser.TryParsePacket(badZeroK, out _));
        Assert.Equal(
            SsdvErasureDecodeStatus.InconsistentMetadata,
            SsdvErasureFecCodec.TryDecode([badZeroK, sys1], SsdvErasurePacketFormat.StandardNoFec256, out _));

        var badEoiRepair = SsdvErasureFecCodec.EncodePacket([sys0, sys1], 2, SsdvErasurePacketFormat.StandardNoFec256);
        badEoiRepair[11] |= 0x04; // EOI + FEC
        BinaryPrimitives.WriteUInt32BigEndian(badEoiRepair.AsSpan(252, 4), SsdvCrc32.Compute(badEoiRepair.AsSpan(1, 251)));
        Assert.False(SsdvPacketParser.TryParsePacket(badEoiRepair, out _));

        // Repeat PacketId < k check for Longjiang-2 218-byte format.
        var lj2Sys = new byte[2][];
        for (var i = 0; i < 2; i++)
        {
            var lj2 = new byte[218];
            ColorFecSsdv.AsSpan(i * 256 + 6, 214).CopyTo(lj2.AsSpan(0, 214));
            if (i == 1)
                lj2[5] |= 0x04;
            BinaryPrimitives.WriteUInt32BigEndian(lj2.AsSpan(214, 4), SsdvCrc32.ComputeLongjiang2(lj2.AsSpan(0, 214)));
            lj2Sys[i] = lj2;
        }

        var badLj2Repair = SsdvErasureFecCodec.EncodePacket(lj2Sys, 2, SsdvErasurePacketFormat.Longjiang218);
        BinaryPrimitives.WriteUInt16BigEndian(badLj2Repair.AsSpan(1, 2), 0); // PacketId = 0 < k (2)
        BinaryPrimitives.WriteUInt32BigEndian(badLj2Repair.AsSpan(214, 4), SsdvCrc32.ComputeLongjiang2(badLj2Repair.AsSpan(0, 214)));

        Assert.Equal(
            SsdvErasureDecodeStatus.InconsistentMetadata,
            SsdvErasureFecCodec.TryDecode([badLj2Repair, lj2Sys[1]], SsdvErasurePacketFormat.Longjiang218, out _));
    }

    private static void AssertExactReferenceDecode(
        byte[] ssdvBytes,
        byte[] expectedJpeg,
        string expectedCallsign,
        byte expectedImageId,
        int expectedPackets)
    {
        var packets = new List<SsdvPacket>();
        Assert.Equal(expectedPackets, SsdvPacketParser.ExtractPackets(ssdvBytes, packets));
        Assert.All(packets, p =>
        {
            Assert.Equal(expectedCallsign, p.Header.Callsign);
            Assert.Equal(expectedImageId, p.Header.ImageId);
            Assert.Equal(0, p.CorrectedErrors);
        });

        var actualJpeg = SsdvJpegReconstructor.Reconstruct(packets);
        Assert.Equal(expectedJpeg, actualJpeg);
    }
}
