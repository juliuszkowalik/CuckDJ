# CuckDJ

CuckDJ 1.0.1 to lokalna aplikacja desktopowa w Avalonia i .NET do układania setów DJ-skich z eksportu XML rekordboxa i zapisywania ich jako playlisty M3U8.

## Uruchomienie

Zainstaluj .NET SDK 10 lub nowszy i uruchom polecenia w katalogu repozytorium.

```sh
dotnet build CuckDJ.slnx
dotnet run --project CuckDJ
```

W Riderze otwórz `CuckDJ.slnx` i uruchom projekt `CuckDJ` jako aplikację .NET.

## Układanie seta

1. Wyeksportuj bibliotekę rekordboxa jako XML i użyj **Import XML**, aby wczytać wspólną kolekcję. **New Set** tworzy pustą setlistę, która korzysta z tej kolekcji. W sekcji **Playlists** wybierz playlisty dla danego seta lub kliknij **Select all**, aby przeglądać całą bibliotekę.
2. Użyj **Rename Set**, aby zmienić nazwę seta. Ustaw minimalną i maksymalną zmianę BPM, a następnie naciśnij Enter lub przejdź do innego pola, aby zapisać ustawienia. **Delete Set** usuwa zapisany projekt po potwierdzeniu. Biblioteka pozostaje dostępna również po usunięciu ostatniego seta.
3. Dodaj pierwszy utwór przyciskiem **+** lub przeciągnij go za uchwyt. Od tego momentu bibliotekę zastępuje panel **Track Suggestions**. Wybierz koniec seta, miejsce obok zaznaczonego utworu lub jego podmianę. Kolejność zmienisz strzałkami, przeciągając uchwyt lub klawiszami **Alt+↑** i **Alt+↓**. Na Windows **Spacja** odtwarza, wstrzymuje lub wznawia utwór zaznaczony na czerwono, a przyciski **←** i **→** w pasku odsłuchu przechodzą między utworami na aktywnej liście. W **Audio** wybierzesz wyjście WASAPI lub ASIO. Użyj **Ctrl+Z**, aby cofnąć ostatnią edycję seta w bieżącej sesji.
4. Kliknij **Export M3U8**, aby zapisać setlistę w UTF-8 w kolejności widocznej w aplikacji. Przed zapisem aplikacja wyświetli ewentualne problemy ze ścieżkami. Użyj **Relink audio**, aby wskazać plik lub folder zastępczy. Jeśli wybierzesz eksport mimo ostrzeżenia, M3U8 zachowa znane ścieżki do niedostępnych plików i pominie pozycje bez poprawnej ścieżki.

Pod każdą propozycją widać punkty w kolejności tempo, Camelot i gatunek. Wynik za tempo premiuje środek zakresu zmiany BPM. Zakres od −6 do +10 premiuje wzrost o +2 BPM. Tempo uwzględnia half-time i double-time, a porównanie tonacji korzysta z kodów Camelota. Przy wstawianiu lub podmianie w środku seta aplikacja sprawdza oba sąsiednie przejścia. Suma czasu utworów nie uwzględnia nakładania się ich w miksie.

## Dane lokalne

Wspólna biblioteka, sety i ustawienia zapisują się w bazie SQLite w katalogu danych lokalnych użytkownika, w pliku `CuckDJ/vibesetlist.sqlite3`. Na Windows jest to `%LOCALAPPDATA%\CuckDJ\vibesetlist.sqlite3`. Jeśli pod nową ścieżką nie ma bazy, CuckDJ otwiera istniejącą bazę Avalonia z katalogu `VibeSetlistCreator`.

Baza obsługuje dane poprzedniej wersji. Aby przenieść dotychczasowe projekty na Windows, zamknij obie aplikacje, zrób kopię zapasową i skopiuj plik `vibesetlist.sqlite3` z katalogu `LocalState` starego pakietu UWP do nowego katalogu danych. Wykonaj to przed dodaniem projektów w wersji Avalonia, ponieważ plik bazy zawiera wszystkie projekty.

Przy pierwszym uruchomieniu aplikacja scala dawne kopie biblioteki ze wszystkich zapisanych setów i zachowuje kolejność utworów w setlistach. Ponowny **Import XML** odświeża wspólną bibliotekę. Utwory użyte w zapisanych setach pozostają w tych setach także wtedy, gdy brakuje ich w nowym eksporcie.

Eksport korzysta ze ścieżek zapisanych w XML lub poprawionych przez **Relink audio**.
