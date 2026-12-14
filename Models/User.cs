#if !PERSIK_DESKTOP
using MongoDB.Bson;
using MongoDB.Bson.Serialization.Attributes;
#endif
using System.ComponentModel;

namespace PersikMusic.Models
{
    public class User : INotifyPropertyChanged
    {
#if !PERSIK_DESKTOP
        [BsonId]
        [BsonRepresentation(BsonType.String)]
#endif
        public Guid Id { get; set; }

        private string _username = string.Empty;
        private string _password = string.Empty;
        private List<string> _favoriteDriveIds = new();

        public string Username
        {
            get => _username;
            set
            {
                if (_username == value) return;
                _username = value;
                OnPropertyChanged(nameof(Username));
            }
        }

        public string Password
        {
            get => _password;
            set
            {
                if (_password == value) return;
                _password = value;
                OnPropertyChanged(nameof(Password));
            }
        }

        public List<string> FavoriteDriveIds
        {
            get => _favoriteDriveIds;
            set
            {
                if (_favoriteDriveIds == value) return;
                _favoriteDriveIds = value ?? new List<string>();
                OnPropertyChanged(nameof(FavoriteDriveIds));
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        protected void OnPropertyChanged(string name)
        {
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        }
    }
}